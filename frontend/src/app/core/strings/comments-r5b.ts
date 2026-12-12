/**
 * Strings of Run 3 round R5b (contract F76-F81, "Frontend"): the shared comment thread scr-cmt-thread on scr-wrq-detail,
 * scr-wom-detail and scr-wom-execute. The names the R3a panel used (Comments ({count}), Add a comment, Comment, Who can see
 * it, Internal, Visible to requester, Post comment, the confirm dialog) stay in requests-r3a.ts and are reused, so the R3a
 * tests keep their accessible names. Imported only by lazily loaded components, so none of it is in the initial bundle (it
 * is at its budget). English only by decision P3. No compliance or legal sign-off statements (stack rules section 1).
 */
export const cm5 = {
  loading: 'Loading comments...',
  loadFailed: 'Comments could not be loaded.',
  deniedTitle: 'You do not have access to this thread',
  deniedBody: 'This needs the permission comments.view. Ask an administrator to grant it. Nothing was changed.',
  unavailableTitle: 'Comments is unavailable',
  unavailableBody: 'The service did not respond. Values are not shown because they cannot be confirmed. Try again shortly.',
  tryAgain: 'Try again',
  readOnly: 'Read only for this role.',

  bodyHint: 'Type @ to mention a person or role. Up to 4000 characters.',
  safetyTitle: 'Safety concern',
  safetyBody: 'New comments are internal. Switch to Visible to requester only on purpose.',
  noRequester: 'This work order has no requester, so its comments stay internal.',
  cancel: 'Cancel',
  cleared: 'The comment was cleared.',
  draftRestored: 'Draft restored. Your comment was kept when the connection dropped.',
  notSent: 'Not saved: the connection dropped. Your comment is kept here.',
  retry: 'Retry',
  rateLimited: 'Too many comments in a short time. Try again in {seconds} seconds.',
  waitUpload: 'Wait until the photos have finished uploading.',

  // mentions (WOM-58)
  pickerLabel: 'People you can mention',
  pickerHint: 'Only people who can already see this record are listed.',
  pickerLoading: 'Looking for people...',
  pickerNone: 'No people match "{q}" among those who can see this record.',
  pickerCount: '{count} people found. Use the arrow keys and Enter to choose.',
  rolePrefix: 'Role: ',
  members: '{count} people',

  // attachments (WOM-57, D6)
  attach: 'Attach a photo',
  attachHint: 'JPEG or PNG.',
  filesLabel: 'Photos to post with the comment',
  uploading: 'Uploading',
  attached: 'Ready',
  notAttached: 'Not attached',
  refused: 'Refused',
  remove: 'Remove {name}',
  removeButton: 'Remove',
  retryFile: 'Retry {name}',
  files: 'Attached photos',
  held: 'Waiting for the safety check',

  // items (WOM-59, WOM-60, WOM-64)
  edited: 'Edited',
  afterClose: 'After close',
  hiddenBy: 'Comment hidden by {name}, {time}, {reason}',
  hiddenByUnknown: 'an administrator',
  hiddenChip: 'Hidden',
  hiddenText: 'Hidden text, shown to administrators:',
  edit: 'Edit',
  minutesLeft: '{minutes} min left to edit',
  hide: 'Hide',
  unhide: 'Unhide',
  makeVisible: 'Make visible to requester',
  revisions: 'View earlier versions',

  // edit
  editLabel: 'Edit comment',
  editField: 'Comment text',
  save: 'Save changes',
  updated: 'Comment updated.',

  // hide / unhide
  hideTitle: 'Hide this comment?',
  hideIntro: 'People without the right to administer comments will see that it was hidden, by whom and why, but not the text. The audit log keeps the original.',
  unhideTitle: 'Unhide this comment?',
  unhideIntro: 'The comment is shown again with its earlier visibility.',
  reason: 'Reason',
  reasonHint: 'Required. Shown with the hidden comment.',
  reasonRequired: 'Give a reason.',
  hideButton: 'Hide comment',
  unhideButton: 'Unhide comment',
  hidden: 'Comment hidden.',
  unhidden: 'Comment shown again.',

  // visibility confirm (second step on a safety concern)
  confirmBody: 'The requester will see this comment and get a notice. This cannot be taken back after posting; you can hide it, and the audit log keeps it.',
  makeVisibleButton: 'Make visible',
  madeVisible: 'The requester can now see the comment.',
  safetyConfirmTitle: 'This is a safety concern. Show it to the requester anyway?',
  safetyConfirmBody: 'Comments on a safety concern stay internal unless you choose otherwise on purpose.',
  safetyConfirmButton: 'Yes, show it to the requester',

  // revisions
  revisionsTitle: 'Earlier versions',
  revisionsNone: 'No earlier versions.',
  revisionLine: 'Version {version}, replaced {time} by {name}',
  revisionsFailed: 'The earlier versions could not be loaded.',
  revisionHidden: 'The text of a hidden comment is shown to comment administrators only.',
  close: 'Close',

  refusedGeneric: 'The change was not saved.',
  denied: 'You do not have permission to do this.',
} as const;
