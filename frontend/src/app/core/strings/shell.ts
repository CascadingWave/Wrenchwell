/**
 * User-facing strings of the usability shell (UX1; Wrenchwell_UI_Standard_v2.md section 9): menu, favorites and recent
 * items, quick find, notification bell, view options, toast, unsaved-changes dialog and session warning.
 * English only by decision P3; whole sentences with named placeholders ({name}), filled with fmt().
 */
export const shl = {
  // Run 6 R4b (PLT-32): the permanent banner of a sandbox organization (from GET /auth/me environment; it has no close)
  sandbox: 'Sandbox: synthetic data for training and testing, not production. Notifications are suppressed and exports are marked SANDBOX.',
  menu: {
    main: 'Main navigation', toggle: 'Menu', narrow: 'Show the icon menu', full: 'Show the full menu',
    favorites: 'Favorites', recent: 'Recent', favLabel: 'Favorite: {label}', addFav: 'Add {label} to favorites', removeFav: 'Remove {label} from favorites',
    addedFav: 'Added {label} to favorites.', removedFav: 'Removed {label} from favorites.',
    groups: { assets: 'Assets', admin: 'Admin', console: 'Operator console' } as Record<string, string>,
  },
  find: {
    box: 'Find pages, assets, label codes', boxHint: 'Quick find (Ctrl K)', title: 'Quick find', label: 'Find a page or record',
    placeholder: 'Type a name, number or code', nothing: 'Nothing found. Try a different word.', searching: 'Searching...',
    unavailable: 'Search is unavailable right now. Pages are still listed.', showAll: 'Show all {group}', close: 'Close quick find',
    hint: 'Arrow keys move, Enter opens, Esc closes.', tooShort: 'Type at least 2 characters to search records.',
    groups: { pages: 'Pages', assets: 'Assets', labels: 'Label codes' } as Record<string, string>,
    pageMeta: 'Page', accountMeta: 'Account', helpMeta: 'Help',
  },
  pages: { account: 'My account', inbox: 'Notifications', preferences: 'Notification preferences', about: 'About Wrenchwell', home: 'Home' },
  bell: {
    name: 'Notifications', nameUnread: 'Notifications, {count} unread', title: 'Notifications', markAll: 'Mark all read',
    markedAll: 'Marked {count} notifications as read.', markedOne: 'Marked 1 notification as read.', empty: 'No notifications',
    emptyBody: 'New notifications appear here.', openInbox: 'Open the full inbox', unread: 'Unread', unavailable: 'Notifications are unavailable right now.', markFailed: 'Could not mark the notifications as read. Nothing changed; try again.',
    undoFailed: 'Could not undo: the notifications stay read. Mark them unread from the inbox.',
  },
  view: {
    button: 'View options', title: 'View options', density: 'Row density', comfortable: 'Comfortable', compact: 'Compact',
    textSize: 'Text size', textSizeValue: '{size}px', theme: 'Colours', light: 'Light', dark: 'Dark', device: 'Follow device',
    note: 'Options apply at once and are remembered for you.',
  },
  // MOB-25 (Run 3 R7b, F135): the connection banner; where a form of the page keeps the draft, the longer text comes from that form (strings/drafts-r7b.ts)
  net: { off: 'You are offline' },
  toast: { undo: 'Undo', undone: 'Undone.', dismiss: 'Dismiss', saved: '{what} saved.' },
  leave: { title: 'Leave this page?', titleNamed: 'Leave {record}?', body: 'Your changes will be lost.', named: 'Your changes to {record} will be lost.', keep: 'Keep editing', discard: 'Leave and discard',
    draft: 'Save draft and leave', bodyDraft: 'Save the draft to resume it later from the list, or discard it.' },
  unsaved: 'Unsaved changes',
  session: {
    warn: 'You will be signed out in {seconds} seconds because of inactivity.', stay: 'Stay signed in',
    failed: 'We could not keep you signed in. You will be signed out in {seconds} seconds. Try again, or copy any unsaved text.',
    retry: 'Try again', announce: 'You will be signed out in {seconds} seconds.',
  },
  account: 'Account: {name}',
  table: {
    showing: 'Showing {shown} of {total} {noun}', filtered: '(filtered)', zone: 'Times shown in {zone}',
    removeFilter: 'Remove filter {label}', clearAll: 'Clear all', appliedFilters: 'Applied filters',
    saved: 'Saved filters', none: 'None', save: 'Save filter', name: 'Name this filter', confirm: 'Save', cancel: 'Cancel',
    remove: 'Delete saved filter', nameRequired: 'Give the filter a name.', nameLong: 'Use 60 characters or fewer.',
    nameControl: 'A filter name cannot contain control characters.', nameTaken: 'There is already a saved filter called {name}.',
    savedOne: 'Saved filter {name} saved.', removedOne: 'Deleted saved filter {name}.', full: 'You can keep up to 20 saved filters for this list.',
  },
};
