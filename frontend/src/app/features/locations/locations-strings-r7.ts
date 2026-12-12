/**
 * Run 7 R3 (ONB-R7-2, ONB-R7-3, ONB-R7-6) user-facing strings of the starter class library panel, Print labels on the location tree and
 * Export CSV on the location and class lists. Lazy: only features/locations imports this file (core/strings/locations is in the menu's
 * start-up bundle and is not changed). English only by decision P3; whole sentences with named placeholders, filled with fmt().
 */
export const locR7 = {
  exportCsv: 'Export all (CSV)',
  exportHint: 'Exports everything at the chosen site, retired included. List filters are not applied.',
  exportClassesHint: 'Exports every class, retired included. List filters are not applied.',
  exportFailed: 'The export could not be prepared. Try again.',
  exported: 'Download started.',
  library: {
    open: 'Add from library',
    title: 'Starter class library',
    intro: 'Pick common asset classes to add. Classes you already have, or a retired class with the same name, are not added again. Nothing is added until you select Add selected classes.',
    present: 'Already in your classes',
    retired: 'Retired class with this name',
    add: 'Add selected classes',
    cancel: 'Cancel',
    noneWhy: 'Choose at least one class.',
    readOnlyWhy: 'Read only for your role. Ask an administrator or planner to add classes.',
    loading: 'Loading the class library.',
    what: 'the class library',
    addedTitle: 'Classes added',
    added: 'Added: {names}.',
    addedNone: 'No class was added.',
    skipped: 'Skipped: {list}.',
    skipPresent: '{name} (already in your classes)',
    skipRetired: '{name} (retired class with this name)',
    skipUnknown: '{name} (not in the library)',
    failed: 'The classes could not be added.',
  },
  tree: {
    select: 'Select {name}',
    print: 'Print labels',
    printWhy: 'Select one or more locations.',
  },
};
