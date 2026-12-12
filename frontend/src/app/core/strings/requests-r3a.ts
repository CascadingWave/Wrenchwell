/**
 * Run 3 R3a strings (request triage, conversion, duplicates, spam, safety, the public status page actions, the comment
 * panel and the "From request" line of the work order detail). Imported ONLY by lazily loaded screens (features/requests
 * detail, convert, comments, public; features/work-orders wo-detail) so nothing here reaches the initial bundle.
 * No legal or conformance claims in any string; the public strings name no staff member and no company.
 */
export const rq3 = {
  common: {
    cancel: 'Cancel', req: '(required)', opt: '(optional)', dash: '-', tryAgain: 'Try again', reload: 'Show the current request',
    fixField: 'Fix 1 field before saving', fixFields: 'Fix {count} fields before saving',
  },

  // ---------- scr-wrq-detail actions (labels as in the UI spec; none repeats an existing name on the page) ----------
  actions: {
    groupLabel: 'Request actions',
    release: 'Release to queue', startReview: 'Start review', convert: 'Approve and convert', ask: 'Ask for information',
    decline: 'Decline', confirmDecline: 'Confirm decline', rejectDecline: 'Reject decline', merge: 'Mark duplicate', unmerge: 'Undo merge',
    spam: 'Mark spam', restore: 'Restore from spam', discard: 'Discard', reopen: 'Reopen', ack: 'Acknowledge', unflag: 'Remove safety flag',
    withdraw: 'Withdraw request',
    readOnly: 'Read only for this role', readOnlyBody: 'Triage actions need the permission requests.triage.',
    // results (toasts)
    released: 'Request {ref} released to the queue. Status is now New.',
    started: 'Review of {ref} started.',
    asked: 'Question sent to the requester. Status is now Needs information.',
    declined: 'Request {ref} declined. The requester sees your message.',
    proposed: 'Decline saved as Pending second review. It is not Declined until a second reviewer confirms.',
    confirmedDecline: 'Decline confirmed. Request {ref} is Declined.',
    rejectedDecline: 'Decline rejected. Request {ref} is back in review.',
    merged: 'Request {ref} merged as a duplicate.',
    unmerged: 'Merge undone. Request {ref} is open again.',
    spammed: 'Request {ref} marked as spam. The sender gets no notice.',
    restored: 'Request {ref} restored to the queue.',
    discarded: 'Held request {ref} discarded.',
    reopened: 'Request {ref} reopened.',
    acked: 'Safety concern acknowledged.',
    unflagged: 'Safety flag removed. The reason is in the history.',
    withdrawn: 'Request {ref} withdrawn.',
    // refusals
    conflictTitle: 'This request was changed by someone else',
    conflictBody: 'Your change was not applied. The page now shows the current request.',
    convertedTitle: 'This request was already approved',
    convertedBody: 'It became work order {number}. Your change was not applied.',
    openOrder: 'Open {number}',
    notChangedTitle: 'The request was not changed',
    notChangedBody: 'Your entries are still here. Nothing was lost.',
    secondReviewerTitle: 'No second reviewer is available',
    secondReviewerBody: 'A safety concern needs a different reviewer to confirm a decline. The request stays open and keeps escalating.',
    spamSafetyTitle: 'A safety concern cannot be marked as spam',
    spamSafetyBody: 'Acknowledge it, or remove the safety flag with a reason first.',
  },

  // ---------- banners on the detail ----------
  banner: {
    heldTitle: 'Held for approval',
    heldBody: 'The contact has not been confirmed. Release it to the queue, or mark it as spam. Only the fallback reviewer and administrators can do this.',
    ackTitle: 'Safety concern - acknowledge now',
    ackBody: 'Designated reviewers were told when it arrived. If nobody acknowledges, it escalates to the fallback reviewer and then to administrators.',
    ackedTitle: 'Safety concern, acknowledged',
    ackedBody: 'Acknowledged {when}{who}.',
    ackedWho: ' by {who}',
    pendingTitle: 'A second reviewer must confirm',
    pendingBody: 'This is a safety concern. The decline is saved as Pending second review. It is not Declined until a different reviewer confirms.',
    convertedTitle: 'Converted to a work order',
    convertedBody: 'Work order {number} ({status}) was created from this request.',
    convertedNoNumber: 'A work order was created from this request.',
    openOrder: 'Open work order {number}',
    declinedTitle: 'Declined',
    declinedBody: 'Message to the requester: "{text}"',
    duplicateTitle: 'Merged as a duplicate',
    duplicateBody: 'Merged into {target}.',
    spamTitle: 'Marked as spam',
    spamBody: 'Left out of the queue. It is kept for the set period and can be restored until then.',
    withdrawnTitle: 'Withdrawn by the requester',
  },

  // ---------- dialogs (form keys of the UI spec - wrq-ask-info, wrq-decline, wrq-duplicate, wrq-spam) ----------
  dialog: {
    askTitle: 'Ask the requester for information', askLabel: 'Ask for information', question: 'Question',
    questionHint: 'Sent through the comment thread. Always visible to the requester.', questionRequired: 'Write the question.',
    sendQuestion: 'Send question',
    declineTitle: 'Decline request', declineLabel: 'Decline request', reason: 'Reason', chooseReason: 'Choose a reason',
    reasonHint: 'From the decline reason list. The requester sees the text below, never internal comments.',
    reasonRequired: 'Choose a reason.', noReasons: 'No decline reasons are set up. An administrator adds them under the list "Request decline reason".',
    message: 'Message to the requester', messageHint: 'Shown exactly as written on the status page and in the email.', messageRequired: 'Write a message to the requester.',
    declineSafetyNote: 'This is a safety concern: your decline is saved as Pending second review until a different reviewer confirms.',
    declineButton: 'Decline request',
    rejectTitle: 'Reject the proposed decline', rejectLabel: 'Reject decline', rejectButton: 'Reject and keep open',
    mergeTitle: 'Mark as duplicate', mergeLabel: 'Mark duplicate', survivor: 'Surviving item', chooseSurvivor: 'Choose the item that stays',
    survivorHint: 'Merged requests stay linked and show in the asset history. A merge can be undone.', survivorRequired: 'Choose the surviving item.',
    noSurvivors: 'No similar open item was found, so there is nothing to merge into.',
    mergeButton: 'Merge',
    unmergeTitle: 'Undo the merge', unmergeLabel: 'Undo merge', unmergeButton: 'Undo merge now',
    spamTitle: 'Mark as spam', spamLabel: 'Mark spam',
    spamIntro: 'The request leaves the queue and the sender gets no notice. It is kept for the admin-set period and can be restored until then.',
    spamButton: 'Mark as spam',
    restoreTitle: 'Restore from spam', restoreLabel: 'Restore from spam', restoreButton: 'Restore',
    discardTitle: 'Discard the held request', discardLabel: 'Discard held request', discardButton: 'Discard now',
    discardIntro: 'The held request leaves the Held tab. It is kept for the retention period and is not sent to the queue.',
    reopenTitle: 'Reopen the request', reopenLabel: 'Reopen request', reopenButton: 'Reopen now',
    unflagTitle: 'Remove the safety flag', unflagLabel: 'Remove safety flag', unflagButton: 'Remove flag',
    unflagIntro: 'The request stops being treated as a safety concern. The reason is kept in the history.',
    withdrawTitle: 'Withdraw this request?', withdrawIntro: 'The reviewers stop working on it. You can send a new report later.',
    withdrawButton: 'Withdraw', keep: 'Keep it',
    reasonText: 'Reason', reasonTextRequired: 'Write a reason.', reasonTextLong: 'Use 1000 characters or fewer.',
    textLong: 'Use 4000 characters or fewer.',
  },

  // ---------- similar open items (WRQ-15) ----------
  similar: {
    title: 'Similar open items', loading: 'Looking for similar open items...', none: 'No similar open items were found.',
    count: '{count} open items match by location, asset or text.', countOne: '1 open item matches by location, asset or text.',
    hint: 'Rule-based match on location, asset and text. No AI.',
    request: 'request', workOrder: 'work order', unavailable: 'Similar items could not be loaded. The rest of the request is shown.',
  },

  // ---------- comment panel (scr-cmt-thread, the R3a subset) ----------
  comments: {
    title: 'Comments ({count})', empty: 'No comments yet', emptyBody: 'Add the first comment. Choose whether the requester can see it.',
    internal: 'Internal', visible: 'Visible to requester', requesterSuffix: ' (requester)', you: 'You', reviewer: 'A reviewer',
    requesterHint: 'You see only comments marked visible to you.',
    formLabel: 'Add a comment', body: 'Comment', bodyHint: 'Plain text, up to 4000 characters.', bodyRequired: 'Write a comment.',
    who: 'Who can see it', whoHint: 'Internal is the default. On a safety concern it stays internal unless you change it on purpose.',
    post: 'Post comment', posted: 'Comment posted.', postedVisible: 'Comment posted. The requester can see it.',
    confirmTitle: 'Show this to the requester?',
    confirmBody: 'The requester will see this comment and get a notice. This cannot be taken back after posting.',
    keepInternal: 'Keep internal', postVisible: 'Post as visible',
    notPostedTitle: 'The comment was not posted', notPostedBody: 'Your comment is kept here. Nothing was lost.',
    replyLabel: 'Reply to the reviewers', reply: 'Your reply', replyHint: 'The reviewers see it. It is added to your request.', replyButton: 'Send reply',
    replied: 'Reply sent.',
  },

  // ---------- requester view on scr-wrq-detail (the signed-in owner) ----------
  requester: {
    statusTitle: 'Status', noNames: 'Someone is looking at this; we do not show names.',
    declinedReason: 'Reason given: "{text}"',
  },

  // ---------- scr-wrq-convert (/requests/:id/convert) ----------
  convert: {
    title: 'Convert to work order', crumb: 'Convert', intro: 'Turn {ref} into a work order.', formLabel: 'Convert request to work order',
    carried: 'Carried over unchanged', carriedWhere: 'Description and location ({location})', carriedPhotos: '{count} photos', carriedPhotosOne: '1 photo',
    carriedComments: '{count} comments, each keeping its visibility ({internal} internal, {visible} visible to the requester)',
    carriedLink: 'The requester link',
    type: 'Work order type', chooseType: 'Choose a type', typeHint: 'From the work order type list.', typeRequired: 'Choose a type.',
    priority: 'Priority', choosePriority: 'Choose a priority', priorityHint: 'The requester suggested "{urgency}". You decide.', priorityRequired: 'Choose a priority.',
    titleLabel: 'Work order title', titleHint: 'Taken from the request. 3 to 200 characters.', titleRequired: 'Write a title of 3 to 200 characters.',
    assets: 'Assets', assetsHint: 'Optional. A location is enough; set the asset now if you know it.', noAssets: 'No asset chosen.', removeAsset: 'Remove asset {asset}',
    noAssign: 'Converting does not assign anyone. Assignment is a separate step on the work order.',
    safetyTitle: 'Safety flag carried over', safetyBody: 'The request is a safety concern, so the work order is flagged. Removing the flag needs a reason and is audited.',
    submit: 'Create work order', working: 'Creating the work order...',
    created: '{number} created from {ref}.',
    alreadyTitle: 'This request was already converted', alreadyBody: 'It became work order {number}. Nothing new was created.', alreadyNoNumber: 'A work order already exists for it. Nothing new was created.',
    openOrder: 'Open {number}', openOrderPlain: 'Open the work order',
    retiredTitle: 'A chosen asset is retired', retiredBody: 'Create the work order on a retired asset only if that is right. Otherwise remove it and choose another.',
    retiredConfirm: 'Create anyway on the retired asset',
    notCreatedTitle: 'The work order was not created', notCreatedBody: 'Your entries are still here. Nothing was lost.',
    notCreatedRetry: 'The connection was lost or the service failed. Your entries are still here. Try again sends the same conversion, so it never creates two work orders.',
    closedTitle: 'This request cannot be converted', closedBody: 'Only an open request can be converted. It is {status} now.',
    deniedTitle: 'You do not have access to converting requests',
    deniedBody: 'This needs the permissions requests.triage and work_orders.create. Ask an administrator to grant them. Nothing was changed.',
    unavailableTitle: 'Conversion is unavailable', unavailableBody: 'The service did not respond. Values are not shown because they cannot be confirmed. Try again shortly.',
    loading: 'Loading the request...', what: 'conversion',
    urgencyUnknown: 'no suggestion',
  },

  // ---------- scr-wrq-public-status additions ----------
  status: {
    commentsTitle: 'Messages ({count})', reviewerAsked: 'A reviewer asked: "{text}"',
    declinedReason: 'Reason given: "{text}"',
    replyLabel: 'Add information', reply: 'Add information', replyHint: 'This is added to your report and seen by the reviewers.',
    replyRequired: 'Write something to send.', replyLong: 'Use 4000 characters or fewer.', send: 'Send', sending: 'Sending...',
    replied: 'Sent. Thank you.',
    replyRate: 'You have sent the most messages allowed for today. Try again tomorrow.',
    notSent: 'It was not sent. Your text is still here. Try again shortly.',
    withdraw: 'Withdraw this report', withdrawTitle: 'Withdraw this report?',
    withdrawBody: 'The reviewers stop working on it. If the problem is still there, send a new report.',
    withdrawConfirm: 'Withdraw report', keep: 'Keep my report', withdrawn: 'Your report was withdrawn.',
    resend: 'Send me the link again',
    resendHint: 'Lost this page? Enter the email address on the report and we email a fresh link to it. The old link then stops working.',
    resendEmail: 'Email address on the report', resendEmailRequired: 'Enter the email address on the report.', resendEmailInvalid: 'Enter an email address like name@example.com.',
    resent: 'If the report is open, a new link is on its way to the email address on it. This link stops working once the new one is sent.',
    resendRate: 'Too many requests for a new link. Try again later.',
  },

  // ---------- queue additions ----------
  queue: {
    heldTitle: 'Submissions held for approval',
    heldBody: 'They came from contacts nobody has confirmed. Open one to release it to the queue, discard it, or mark it as spam.',
    spamHint: 'Spam is kept for the set period, then removed by the retention rules. Open one to restore it until then.',
  },

  // ---------- work order detail (WOM-01 AC1) ----------
  workOrder: {
    fromRequest: 'From request', fromRequestLabel: 'Open request {ref}',
  },
};
