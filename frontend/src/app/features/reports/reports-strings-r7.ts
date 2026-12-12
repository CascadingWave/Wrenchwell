/**
 * Run 7 R3 user-facing strings of the reports chunk: the Home "First steps" card (ONB-R7-4), queued report exports and My exports
 * (ONB-R7-8) and the onboarding links (ONB-R7-1, ONB-R7-3). Lazy: only features/reports imports this file. English only by decision P3;
 * whole sentences with named placeholders, filled with fmt().
 */
export const rptR7 = {
  firstSteps: {
    title: 'First steps',
    done: '{n} of {total} done',
    caption: 'First steps',
    loading: 'Loading the first steps.',
    failed: 'First steps could not be loaded.',
    retry: 'Try again',
    needs: 'Needs {needs}',
    count: '{n} recorded',
    states: { done: 'Done', todo: 'To do', blocked: 'Blocked' } as Record<string, string>,
    labels: {
      site: 'Add a site', classes: 'Add asset classes', locations: 'Add locations', assets: 'Add assets', labels: 'Print labels', people: 'Invite people',
      schedules: 'Set up a PM schedule', mail: 'Set up mail', import_sequence: 'Finish the import sequence',
    } as Record<string, string>,
  },
  exports: {
    queuedTitle: 'Export queued',
    queuedBody: 'This export has {rows} rows, so it is prepared in the background. You can leave this page; it is listed under My exports in the Report catalog.',
    states: { queued: 'Queued', running: 'Being prepared', ready: 'Ready', failed: 'Failed', cancelled: 'Cancelled', expired: 'Expired' } as Record<string, string>,
    check: 'Check status',
    cancel: 'Cancel export',
    download: 'Download export',
    until: 'Available until {date}',
    failedNoReason: 'The export could not be prepared. Export again.',
    actionFailed: 'The export could not be updated. Try again.',
    mine: 'My exports',
    report: 'Report',
    rows: 'Rows',
    requested: 'Requested',
    state: 'State',
    actions: 'Actions',
    none: 'No queued exports.',
    loading: 'Loading your exports.',
    loadFailed: 'Your exports could not be loaded.',
  },
  onboarding: {
    importPeople: 'Import people',
    /** The people step's note when the users import is offered (Invite on Users and Import people follow). */
    peopleNote: 'Invite or import people.',
    printLabels: 'Print labels',
    printLabelsFor: 'Print labels for {label}',
  },
};
