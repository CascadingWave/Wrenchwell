/**
 * User-facing strings for round R5a: CSV import (scr-ast-import-wizard, scr-ast-import-list, scr-ast-import-detail;
 * AST-08). English only by decision P3; whole sentences with named placeholders ({name}), filled with fmt().
 */
import { impNav } from './imports-nav';

export const imp = {
  nav: impNav,
  common: {
    req: '(required)', opt: '(optional)', any: 'Any', dash: '-', cancel: 'Cancel', back: 'Back', next: 'Next', apply: 'Apply filters', clearAll: 'Clear all filters',
    clearFilter: 'Clear filter: {filter}', assets: 'Assets', imports: 'Imports', downloadErrors: 'Download error report', downloadSource: 'Download source file',
    zoneNote: 'Times in the organization time zone ({zone}).', yes: 'yes', no: 'no',
  },
  kinds: {
    asset_classes: 'Asset classes', locations: 'Locations', assets: 'Assets', asset_hierarchy: 'Asset hierarchy', meters: 'Meters', meter_readings: 'Meter readings',
    parts: 'Parts', stock_levels: 'Stock levels', vendors: 'Vendors', // Run 5 R4b (INV-33)
    users: 'People', // Run 7 R3 (ONB-R7-1): pending invitations only
  } as Record<string, string>,
  statuses: {
    uploaded: 'Uploaded', validated: 'Validated', dry_run_done: 'Dry run done', committed: 'Committed', rejected: 'Rejected', undone: 'Undone',
    discarded: 'Discarded',
  } as Record<string, string>,
  outcomes: {
    created: 'Created', updated: 'Updated', unchanged: 'Unchanged', error: 'Error', skipped: 'Skipped', pending: 'Not imported',
  } as Record<string, string>,
  modes: { create_only: 'Create only', update: 'Update existing' } as Record<string, string>,

  // ---------- scr-ast-import-list ----------
  list: {
    title: 'Imports', intro: 'CSV import batches and their results.', start: 'Start import', roleNote: 'Read only for your role (no Start import).',
    filterLabel: 'Filter imports', status: 'Filter: status', kind: 'Filter: kind', chipStatus: 'Status: {value}', chipKind: 'Kind: {value}',
    caption: 'Import batches', batch: 'Batch', kindCol: 'Kind', file: 'File name', by: 'Uploaded by', uploaded: 'Uploaded', statusCol: 'Status', rows: 'Rows (ok / error)',
    rowsValue: '{total} ({ok} / {error})', actions: 'Actions', open: 'Open batch', openNamed: 'Open batch {batch}', errorsNamed: 'Download error report of {batch}',
    loading: 'Loading imports...', empty: 'No imports yet', emptyBody: 'Start an import to bring in classes, locations, assets, meters or meter readings.',
    noResults: 'No imports match these filters', noResultsBody: 'Try fewer filters or a different search.', what: 'imports list', whatData: 'Imports',
    unavailableTitle: 'Imports data is unavailable',
    unavailableBody: 'The service did not respond. Counts and statuses are not shown because they cannot be confirmed. Try again shortly or contact your administrator.',
    // UX1 Round B (Standard 9.3, 9.4, 9.6, 10.4)
    startWhy: 'Read only for your role. Ask an administrator or planner to start imports.', noun: 'import batches',
    draft: 'Draft - step {step} of {of}', resume: 'Resume', discard: 'Discard',
    discardTitle: 'Discard draft {batch}?',
    discardBody: 'The staged rows of {batch} ({file}) are dropped and the batch is listed as Discarded. Nothing was imported from it. This cannot be undone.',
    discardConfirm: 'Discard draft', discarded: 'Draft {batch} discarded.',
    othersTitle: 'Drafts by others', othersIntro: 'Unfinished imports of other people. You can discard one; only its owner can resume it.',
    othersCaption: 'Drafts by others', owner: 'Owner', started: 'Started', stepCol: 'Step', stepValue: 'Step {step} of {of}',
    othersEmpty: 'No drafts by other people.', othersLoading: 'Loading drafts by others...', othersWhat: 'drafts by others',
  },

  // ---------- scr-ast-import-wizard ----------
  wizard: {
    stepsLabel: 'Import steps',
    title: 'Import wizard', crumb: 'New import', intro: 'Template, upload, mode, dry run, commit.', steps: 'Import steps',
    step1: 'Choose template', step2: 'Upload CSV', step3: 'Choose mode', step4: 'Dry run', step5: 'Commit batch',
    step1Title: 'Step 1: Choose template', step2Title: 'Step 2: Upload CSV', step3Title: 'Step 3: Choose mode', step4Title: 'Step 4: Dry run', step5Title: 'Step 5: Commit batch',
    template: 'Choose template', templateHint: 'Headers that differ from the template can be matched to its columns in step 2.', chooseTemplate: 'Choose a template.',
    templates: 'Import templates', templateCol: 'Template', required: 'Required columns', order: 'Import order', download: 'Download template',
    downloadNamed: 'Download the {kind} template', orderValue: '{order}', parentsFirst: '{order} (parents first)',
    file: 'Upload CSV', fileHint: 'Checked for encoding (UTF-8), comma delimiter, headers, required columns, size and row limits (limits are set by rule data). The same file uploaded twice warns and creates nothing new.',
    chooseFile: 'Choose a CSV file.', notCsv: 'Choose a file that ends in .csv.', uploading: 'Checking the file...', uploaded: 'File {name} checked: {rows} rows staged in batch {batch}.',
    fixTitle: 'Fix the file and upload again', fixBody: 'Step 2 has {count} error(s).', warningsTitle: 'Check before you continue',
    modeCreate: 'Choose mode: create only', modeUpdate: 'Choose mode: update existing (matched by external key)',
    skip: 'Skip bad rows option (import the valid rows; bad rows go to the error file)', modeHint: 'By default nothing is imported if any row is bad (all-or-nothing).',
    dryIntro: 'Same logic as commit, inside a rolled-back transaction; nothing is written.', runDry: 'Run dry run', running: 'Running the dry run...',
    resultCaption: 'Dry run result', row: 'Row', outcome: 'Outcome', message: 'Message', dryNeeded: 'Run the dry run before you continue.',
    drySummary: 'Dry run: {created} to create, {updated} to update, {unchanged} unchanged, {errors} with errors.',
    commitSummaryAll: 'Dry run done: {valid} valid rows, {bad} bad rows. Skip bad rows is off: {outcome}',
    commitAllOk: 'all rows import.', commitNothing: 'nothing imports while any row is bad. Go back to fix the file, or turn on skip bad rows.',
    commitSummarySkip: 'Dry run done: {valid} valid rows, {bad} bad rows. Skip bad rows is on, so {valid} rows import and the error file holds {bad}.',
    commit: 'Commit batch', progressTitle: 'Commit in progress', progressBody: 'Batch {batch}: applying {rows} rows. Keep this page open; the result opens when the commit finishes.',
    applying: 'Applying rows...', deniedTitle: 'You do not have permission to start imports', deniedBody: 'Importing needs Administrator or Planner rights.',
    deniedWhy: 'Unavailable for your role.', errorTitle: 'The import could not continue', unavailableTitle: 'Import service is unavailable',
    unavailableBody: 'The service did not respond. Values are not shown because they cannot be confirmed. Try again shortly.', what: 'import', loading: 'Loading templates...',
    rowsShown: '{shown} of {total} rows shown; {errors} errors',
    // UX1 Round B (Standard 10.2-10.7, 10.9)
    recordNew: 'the new import', recordNamed: 'Import {batch}', fieldError: '{field}: {message}',
    templateFixed: 'The template is fixed for batch {batch}. To use another template, start a new import.',
    fileFixed: 'File {name} is uploaded as batch {batch} ({rows} rows). To use another file, start a new import; this draft can be discarded from the import list.',
    draftKept: 'Draft {batch} is kept on the server. Cancel leaves it in the import list, where you can resume or discard it.',
    commitWhy: 'Read only for your role. Ask an administrator or planner to commit imports.',
    summary: 'Your answers', change: 'Change', changeNamed: 'Change step {n}, {label}', sumTemplate: 'Template', sumFile: 'File', sumFileValue: '{name} ({rows} rows)',
    sumBatch: 'Batch', sumMode: 'Mode', sumSkip: 'Skip bad rows', on: 'On', off: 'Off', sumResult: 'Result', sumResultValue: '{valid} valid rows, {bad} bad rows',
    notFound: 'This import does not exist or is not available to you', notFoundBody: 'An unfinished import is visible only to the person who started it. Nothing further is disclosed.',
    committedToast: 'Import {batch} committed.',
  },

  // ---------- scr-ast-import-detail ----------
  detail: {
    title: 'Import batch {batch}', intro: 'Rows, outcomes and the records they created.', roleNote: 'Read only for your role; only administrators can undo.',
    card: 'Batch', number: 'Batch number', kind: 'Template / kind', kindValue: '{kind} (version {version})', file: 'File name', fileValue: '{name} ({size} KB, hash {hash})',
    mode: 'Mode', modeValue: '{mode}; skip bad rows: {skip}', status: 'Status', uploadedBy: 'Uploaded by', uploadedValue: '{name}, {when}', committed: 'Committed',
    counts: 'Created / updated / unchanged / error', countsValue: '{created} / {updated} / {unchanged} / {errors}', version: 'Version', duplicate: 'Same file as batch',
    undo: 'Undo batch', lockedTitle: 'Undo is not available', lockedWhy: 'Locked: {reason}', undoTitle: 'Undo batch {batch}',
    undoBody: 'Retires or closes the {count} records this batch created (records are never deleted). Allowed only because nothing it created has since been edited or used. One batch audit event is written.',
    undoReason: 'Reason for undoing', undone: 'Batch {batch} was undone.', resume: 'Continue in the wizard',
    rows: 'Rows', filterLabel: 'Filter rows', outcome: 'Filter: outcome', caption: 'Import rows', row: 'Row', raw: 'Raw values', outcomeCol: 'Outcome', messages: 'Messages per column',
    record: 'Record', openRecord: 'Open record of row {row}', what: 'import batch', whatData: 'Import batch', unavailableTitle: 'Import batch data is unavailable',
    unavailableBody: 'The service did not respond. Values are not shown because they cannot be confirmed. Try again shortly.', notFound: 'This record does not exist or was removed',
    notFoundBody: 'It may belong to another organization or no longer be available to you. Nothing further is disclosed.', backToList: 'Back to imports', loading: 'Loading the batch...',
    noRows: 'No rows match this filter.',
    // UX1 Round B: confirmation after commit (Standard 10.6) and the draft state (10.4)
    committedTitle: 'Batch committed', committedBody: '{created} created, {updated} updated, {unchanged} unchanged. {errors} rows are in the error file.',
    nextTitle: 'What happens next', next1: 'An administrator can undo the batch while nothing it created has been edited or used; after that, records are retired instead.',
    next2: 'An audit event records the import.', draftNote: 'This import is not committed yet: {draft}. Only you can see it.',
  },
};
