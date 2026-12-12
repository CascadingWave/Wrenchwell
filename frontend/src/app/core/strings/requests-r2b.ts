/**
 * User-facing strings of Run 3 round R2b (request categories, routing, the queue and the request detail read view: WRQ-10,
 * WRQ-11, PEN-31 AC5, MOB-02 AC2). A file of its own so it loads only with the lazily loaded request screens (the initial
 * bundle carries only the menu labels in requests-nav.ts). English only by decision P3; whole sentences with named
 * placeholders ({name}) filled with fmt() from core/i18n. Wording from the mockups design/ui-spec/scr-wrq-queue,
 * -detail, -category-list and -category-form; routes and the routing page from the R2b contract. Safety is always a word,
 * never a colour alone; never "compliant". The routing page never shows the words Cancel, Hold, Delete or Save (contract).
 */
export const rq2 = {
  common: {
    req: '(required)', opt: '(optional)', yes: 'Yes', no: 'No', dash: '-', loading: 'Loading...', tryAgain: 'Try again', cancel: 'Cancel',
    fixField: 'Fix 1 thing before saving', fixFields: 'Fix {count} things before saving', fixBelow: 'Fix the fields marked below.',
    safety: 'Safety', crumbSettings: 'Settings', crumbRequests: 'Requests',
  },

  /** Request status codes (spec 4.4) as words, for history rows and filters (the queue rows use the server's label). */
  status: {
    awaiting_confirmation: 'Awaiting confirmation', held: 'Held - unknown contact', new: 'New', in_review: 'In review',
    needs_information: 'Needs information', pending_second_review: 'Pending second review', converted: 'Converted',
    declined: 'Declined', duplicate: 'Duplicate', spam: 'Spam', withdrawn: 'Withdrawn',
  } as Record<string, string>,
  source: { signed_in: 'Signed in', staff_entered: 'Staff entry', link: 'Public link', qr: 'QR code' } as Record<string, string>,

  // ---------- category questions on the request forms (staff add, public form) ----------
  fields: {
    category: 'Category', chooseCategory: 'No category', categoryHint: 'Choosing a category may add a few questions.',
    categoryRetired: 'This category is no longer offered. Choose another.',
    answerRequired: 'Answer this question.', numberInvalid: 'Enter a number.', dateInvalid: 'Enter a date.', choose: 'Choose one',
    yes: 'Yes', no: 'No',
  },

  // ---------- scr-wrq-queue (/requests) ----------
  queue: {
    title: 'Requests', crumb: 'Requests', intro: 'Requests to triage. Safety concerns first.', introOwn: 'Requests you reported, newest first.',
    add: 'Add request', filterLabel: 'Filter requests', search: 'Search', searchHint: 'Reference, problem or location.',
    site: 'Filter: Site', anySite: 'Any site', category: 'Filter: Category', anyCategory: 'Any category',
    safetyOnly: 'Safety concerns only', source: 'Filter: Source', anySource: 'Any source', myTeams: 'My teams',
    myTeamsHint: 'Only requests routed to a team you belong to.', apply: 'Apply filters', clear: 'Clear all filters',
    tabsLabel: 'Request lists', tabTriage: 'Needs triage', tabHeld: 'Held', tabInfo: 'Needs information', tabClosed: 'Closed', tabSpam: 'Spam',
    tabCount: '{label} ({count})',
    pinned: 'Safety concerns are pinned to the top of every list and marked with the word Safety.',
    caption: 'Requests', colRef: 'Reference', colWhat: 'Summary', colWhere: 'Location or asset', colCategory: 'Category', colTeam: 'Team',
    colSource: 'Source', colAge: 'Age', colStatus: 'Status', notRouted: 'Not routed', noun: 'requests',
    ageToday: 'Today', ageOne: '1 day', ageDays: '{days} days',
    searchChip: 'Search: {q}', siteChip: 'Site: {site}', categoryChip: 'Category: {category}', sourceChip: 'Source: {source}',
    safetyChip: 'Safety concerns only', myTeamsChip: 'My teams',
    empty: 'No requests to triage', emptyBody: 'New requests from the public link, staff and signed-in people appear here.',
    emptyOwn: 'You have not reported anything yet.', noResults: 'No requests match these filters', noResultsBody: 'Try fewer filters or a different search.',
    loading: 'Loading requests...', what: 'request queue',
    errorTitle: 'The request queue could not be loaded', unavailableTitle: 'The request queue is unavailable',
    unavailableBody: 'The service did not respond. Values are not shown because they cannot be confirmed. Try again shortly.',
    deniedTitle: 'You do not have access to the request queue',
    deniedBody: 'This needs the permission requests.view. Technicians and operators see only their own requests. Nothing was changed.',
  },

  // ---------- scr-wrq-detail (/requests/:id), read view in R2b ----------
  detail: {
    title: 'Request {ref}', crumb: '{ref}', loading: 'Loading the request...', what: 'request',
    sub: 'Reported {age}.', tabsLabel: 'Request sections', tabDetails: 'Details', tabHistory: 'History',
    safetyTitle: 'Safety concern', safetyBody: 'The person who reported this marked it as a safety concern.',
    request: 'Request', reference: 'Reference', reported: 'Reported', reportedBy: '{when} by {who} ({source})', reportedAt: '{when} ({source})',
    problem: 'Problem', location: 'Location', site: 'Site', asset: 'Asset', noAsset: 'Not set',
    category: 'Category', noCategory: 'No category', categoryVersion: '{name} (form version {version})',
    routed: 'Routed to', notRouted: 'Not routed: every reviewer of the site sees it.',
    urgency: 'Requester suggested', urgencyNote: '{urgency} (a suggestion only)',
    answers: 'Answers to the category questions', answersVersion: 'Questions as they were in form version {version}.', noAnswer: 'Not answered',
    requester: 'Requester', name: 'Name', email: 'Email', verified: 'Email confirmed', noName: 'Not given',
    photos: 'Photos ({count})', photoHeld: 'Photo held: not yet scanned', photoChecked: 'Photo {n} checked ({type})', noPhotos: 'No photos.',
    historyCaption: 'Status history', colWhen: 'When', colFrom: 'From', colTo: 'To', colBy: 'By', colReason: 'Reason', noHistory: 'No status changes yet.',
    notFoundTitle: 'This request cannot be found', notFoundBody: 'It may be at a site you cannot see, or the link is wrong. Nothing was changed.',
    unavailableTitle: 'The request is unavailable', unavailableBody: 'The service did not respond. Try again shortly.',
    back: 'Back to requests', zone: 'Times shown in your browser time zone.',
  },

  // ---------- scr-wrq-category-list (/admin/requests/categories) ----------
  catList: {
    title: 'Request categories', intro: 'Categories people choose when they report a problem, with the extra questions each one asks.',
    add: 'Add category', addWhy: 'Adding categories needs requests.administer.',
    caption: 'Request categories', colName: 'Name', colRoutes: 'Routes to', colQuestions: 'Questions', colRequired: 'Required questions',
    colPublic: 'On public form', colVersion: 'Form version', colStatus: 'Status', active: 'Active', retired: 'Retired', locked: 'Always offered',
    publicYes: 'Yes', publicNo: 'No (staff only)', noTeam: 'Site default queue', noun: 'categories',
    empty: 'No categories yet', emptyBody: 'Add a category to group requests and route them.',
    loading: 'Loading categories...', what: 'request categories', readOnly: 'Read only for this role. Changes need requests.administer.',
  },

  // ---------- scr-wrq-category-form (/admin/requests/categories/:id and /new) ----------
  catForm: {
    titleNew: 'Add category', titleEdit: 'Request category: {name}', crumbNew: 'Add category', formLabel: 'Request category',
    name: 'Name', nameHint: 'Shown to people choosing a category.', nameRequired: 'Enter a name.', nameLong: 'Use 100 characters or fewer.',
    team: 'Route to', teamHint: 'The team whose queue receives these requests when no routing rule is more specific. Leave empty to use the site default queue.',
    noTeam: 'Site default queue', sortOrder: 'Order in the list', sortHint: 'Lower numbers come first.', sortInvalid: 'Enter a whole number.',
    questions: 'Extra questions on the form', questionsHint: 'Changing the questions creates a new form version. Requests keep the version they were sent with.',
    noQuestions: 'No extra questions.',
    question: 'Question', questionN: 'Question {n}', type: 'Type', required: 'Required', visible: 'Show on the public form',
    visibleHint: 'Off by default: anonymous reporters see only the questions marked here.',
    choices: 'Choices', choicesHint: 'One per line.', choicesRequired: 'Add at least one choice.',
    questionRequired: 'Enter the question.', questionDup: 'Two questions have the same text.',
    addQuestion: 'Add question', removeQuestion: 'Remove question {n}', moveNote: 'Questions appear on the form in this order.',
    types: { text: 'Text', number: 'Number', date: 'Date', pick: 'Pick list', checkbox: 'Checkbox', yesno: 'Yes / No' } as Record<string, string>,
    note: 'Version note', noteHint: 'What changed and why. Kept with the form version.',
    version: 'Version {version}', currentVersion: 'Current form: Version {version}',
    history: 'Form versions', historyCaption: 'Form versions', colVersion: 'Version', colWhen: 'Created', colBy: 'By', colNote: 'Note', colQuestions: 'Questions',
    submit: 'Save category', saving: 'Saving...',
    created: 'Category "{name}" added (version {version}).', updated: 'Category "{name}" updated. Current form: version {version}.',
    retire: 'Retire category', activate: 'Activate category', retired: 'Category "{name}" retired.', activated: 'Category "{name}" is active again.',
    retireTitle: 'Retire this category?', retireBody: 'It is no longer offered on request forms. Requests that used it keep it.',
    lockedNote: 'This category is always offered, so it cannot be retired.', statusRetired: 'This category is retired and is not offered on request forms.',
    errorTitle: 'The category was not saved', conflict: 'Someone else changed this category. Reload it to see their change, then try again.',
    reload: 'Reload', dupName: 'Another category already has this name.',
    deniedTitle: 'You do not have access to changing request categories', deniedBody: 'This needs the permission requests.administer. Nothing was changed.',
    loading: 'Loading the category...', what: 'category',
  },

  // ---------- request routing (/admin/requests/routing): never the words Cancel, Hold, Delete or Save ----------
  routing: {
    title: 'Request routing', intro: 'Choose which team queue receives new requests. A change applies only to requests sent after it.',
    site: 'Site', siteHint: 'Routing is set per site.',
    queueTitle: 'Default queue', queue: 'Default queue', queueHint: 'Requests that no rule matches go here. A site needs one before its public link can be switched on.',
    chooseTeam: 'Choose a team', setQueue: 'Set default queue', queueSet: 'Default queue of {site} is now {team}.', queueRequired: 'Choose a team.',
    noQueue: 'No default queue yet.',
    rulesTitle: 'Rules', rulesHint: 'The most specific active rule wins: category and place, then place, then category, then the default queue.',
    caption: 'Routing rules', colCategory: 'Category', colLocation: 'Location', colTeam: 'Team', colStatus: 'Status', colActions: 'Actions',
    anyCategory: 'Any category', anyLocation: 'Anywhere at the site', active: 'Active', retiredStatus: 'Retired', teamRetired: 'Team retired',
    noRules: 'No rules yet. Every request goes to the default queue.',
    addRule: 'Add rule', ruleTitle: 'New rule', category: 'Category', location: 'Location', team: 'Team',
    locationHint: 'The rule also covers the places inside it.', teamRequired: 'Choose a team.', needOne: 'Choose a category, a location or both.',
    close: 'Close', ruleAdded: 'Rule added: {category} to {team}.', retireRule: 'Retire rule', ruleRetired: 'Rule retired.',
    retireRuleName: 'Retire rule {category} to {team}',
    errorTitle: 'The change was not made', conflict: 'Someone else changed this rule. The list was reloaded.',
    noTeams: 'No teams could be listed. Teams are set up under Admin, Teams.',
    deniedTitle: 'You do not have access to request routing', deniedBody: 'This needs the permission requests.administer. Nothing was changed.',
    loading: 'Loading routing...', what: 'request routing',
  },
};
