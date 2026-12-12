/**
 * User-facing strings for round R5b: label printing (scr-ast-label-print), the asset detail Labels section, scanning
 * (scr-ast-scan) and operator and driver badge sign-in (scr-idn-badge-signin) and badge administration (user detail).
 * English only by decision P3; whole sentences with named placeholders ({name}), filled with fmt() from core/i18n.
 */
export const lbl = {
  nav: { labels: 'Labels', scan: 'Scan' },
  common: { req: '(required)', opt: '(optional)', cancel: 'Cancel', dash: '-', loading: 'Loading...' },

  // ---------- scr-ast-label-print ----------
  print: {
    title: 'Print labels', crumbAssets: 'Assets', crumb: 'Labels', intro: 'Choose assets and a format, preview, then print.',
    roleNote: 'Supervisors and technicians can view only; printing is for administrators and planners.', roleChip: 'Role note',
    step1: '1. Select assets', step2: '2. Select format', step3: '3. Print preview (black and white safe)', selectCaption: 'Select assets',
    selectCol: 'Select', tag: 'Asset tag', name: 'Name', location: 'Location', lastTag: 'Last printed tag', select: 'Select {tag}', selectAll: 'Select all',
    reprintRecommended: 'Reprint recommended', retired: 'Retired', truncated: 'Showing the first {count} of {total} assets. Narrow the location to print the rest.',
    format: 'Select format', formatHint: 'Format controls code kind (QR or Code 128), error correction, quiet zone and fields printed.',
    copies: 'Copies', copiesHint: 'Labels per asset, 1 to 99.', output: 'Output', outputHtml: 'Print-ready pages', outputZpl: 'ZPL file for the label printer',
    outputHint: 'ZPL is sent to the label printer by your own printing tools; no driver is installed by Wrenchwell.',
    previewBtn: 'Print preview', alignment: 'Test print alignment page', printBtn: 'Print', reprintBtn: 'Reprint with reason',
    previewHint: 'Each label shows the QR code, human-readable code, tag, name, location and licensee name. The code encodes the permanent short code, so the old code stays valid after a reprint. Print-ready HTML pages; PDF is deferred.',
    previewEmpty: 'Choose assets and a format, then select Print preview.', qrFor: 'QR code for {code}', barFor: 'Barcode for {code}',
    reprintNeeded: '{count} selected assets already have printed labels. Use Reprint with reason.', printDenied: 'Print is unavailable for your role.',
    reprintTitle: 'Reprint with reason', reprintBody: 'Writes a label print record and an audit event for each selected asset.', reason: 'Reason', reprint: 'Reprint',
    giveReason: 'Give a reason.', printed: 'Printed {count} labels. A label print record and an audit event were written for each asset.',
    zplSaved: 'ZPL file {name} prepared for {count} assets. Send it to the label printer.',
    recordsTitle: 'Label print records', recordsCaption: 'Label print records', printedAt: 'Printed', by: 'By', formatCol: 'Format', code: 'Code', tagAtPrint: 'Tag at print',
    reasonCol: 'Reason', firstPrint: 'First print', noRecords: 'No labels printed yet for the selected assets.',
    emptyTitle: 'No assets selected', emptyBody: 'Select one or more assets to preview labels.', openList: 'Open the asset list',
    deniedTitle: 'You do not have permission to print labels', deniedBody: 'Print needs Administrator or Planner rights. You can view label records.',
    errorTitle: 'The labels could not be prepared', errorBody: 'The request failed. No label print record was written.',
    unavailableTitle: 'Label data is unavailable', unavailableBody: 'The service did not respond. Values are not shown because they cannot be confirmed. Try again shortly.',
    what: 'labels', whatData: 'Label data', noun: 'assets', recordsNoun: 'label print records',
  },

  // ---------- asset detail: Labels section ----------
  section: {
    title: 'Labels', caption: 'Label print records', printLabel: 'Print label', reprintLabel: 'Reprint label', none: 'No label has been printed for this asset yet.',
    reprintNote: 'The tag changed after the last label was printed. Reprint recommended.', notPermitted: 'Label records are shown to roles with label access.',
  },

  // ---------- scr-ast-scan ----------
  scan: {
    title: 'Scan label', crumb: 'Scan', intro: 'Scan a label or type the code.', assets: 'Assets', start: 'Start camera', stop: 'Stop camera', torch: 'Torch',
    viewfinder: 'Point the camera at a label', ready: 'Ready. Nothing scanned yet.', again: 'Scan again', blocked: 'Camera blocked', noCamera: 'No camera',
    oneStep: 'A valid label opens the asset in one step with no confirmation. A scan link opened before sign-in returns to the asset after sign-in.',
    typed: 'Enter code by typing', typedHint: 'The human-readable code printed on the label.', open: 'Open asset', looking: 'Looking up {code}...',
    notFoundTitle: 'Not found in your organization', notFoundBody: 'That code does not match an asset you can open. Check the label or type the code.',
    emptyCode: 'Type the code printed on the label.', notAssetLabel: 'That is a badge, not an asset label. Scan the asset label.',
    unavailableTitle: 'Asset lookup is unavailable', unavailableBody: 'The service did not respond. Values are not shown because they cannot be confirmed. Try again shortly.',
    deniedTitle: 'You do not have permission to open this asset', deniedBody: 'Your role does not include viewing assets.',
    camDeniedTitle: 'Camera access is blocked',
    camDeniedBody: 'Allow camera access in the browser site settings (lock icon in the address bar, then Camera, then Allow) and reload. You can type the code below meanwhile.',
    camUnavailableTitle: 'The camera is not available',
    camUnavailableBody: 'This page is not served over a secure connection, or no camera was found. Type the code below; it opens the same asset.',
    noTorch: 'This device does not support a torch, so the control is hidden.', foundTitle: 'Found {tag}', foundBody: '{name} (current tag {tag}). Opening the asset.',
    offline: 'No signal. Scanning needs a connection in this release; opening a result offline arrives with the mobile app.',
    videoLabel: 'Camera view',
  },

  // ---------- scr-idn-badge-signin ----------
  badge: {
    title: 'Badge sign-in', crumbSignIn: 'Sign in', intro: 'Scan your badge, then enter your PIN. No second factor for operators and drivers.',
    scanBadge: 'Scan badge', stop: 'Stop camera', viewfinder: 'Point the camera at your badge', typed: 'Enter badge code by typing', next: 'Next',
    loading: 'Loading badge...', pinTitle: 'Enter PIN', pin: 'PIN', pinHint: 'Repeated digits and 1234 are not allowed as PINs.', signIn: 'Sign in', back: 'Back',
    wrongPin: 'PIN not accepted. {used} of {allowed} attempts used.', enterPin: 'Enter your PIN.', enterCode: 'Enter the badge code.',
    signedInTitle: 'Signed in as {name}', signedInBody: '{sites}: inspect and report only.', allSites: 'All sites', continue: 'Scan an asset', signOut: 'Sign out',
    errorTitle: 'We could not sign you in with that badge', errorBody: 'The same message is shown for unknown, revoked and deactivated badges.',
    lockedTitle: 'This badge is locked on this device', lockedBody: 'Too many wrong PINs. A supervisor has been notified. Ask a supervisor to unlock it.',
    limitedTitle: 'Too many attempts on this device', limitedBody: 'Wait a few minutes and try again.',
    idleTitle: 'Enter your PIN again', idleBody: 'The device was idle past the short timeout.',
    unavailableTitle: 'Badge sign-in is unavailable', unavailableBody: 'The service did not respond. Values are not shown because they cannot be confirmed. Try again shortly or contact your administrator.',
    noCameraTitle: 'The camera is unavailable', noCameraBody: 'Camera access needs permission and a secure (https) connection. Type the badge code instead.',
    notBadge: 'That is an asset label, not a badge. Scan your badge.', link: 'Operator or driver? Sign in with your badge',
  },

  // ---------- user detail: Badge and PIN ----------
  badgeAdmin: {
    title: 'Badge and PIN', token: 'Badge token', issuedChip: 'Issued', revokedChip: 'Revoked', lockedChip: 'Locked', noneChip: 'No badge', opaque: '(opaque value; never the user id)',
    issued: 'Issued', revoked: 'Revoked', notRevoked: 'not revoked', pinLabel: 'PIN', pinSet: 'Set', neverShown: '(never displayed)', lockedUntil: 'Locked until {time}',
    issue: 'Issue badge', reissue: 'Issue a new badge', revoke: 'Revoke badge', resetPin: 'Reset PIN', print: 'Print badge',
    hint: 'Badge and PIN apply to operator or driver users. Weak PINs (repeated digits, 1234) cannot be set. A revoked badge is refused at sign-in.',
    ineligible: 'A badge cannot be issued: {reason}', issueTitle: 'Issue badge for {name}', issueBody: 'Any earlier badge of this person stops working. The badge code is shown once, for printing.',
    resetTitle: 'Reset PIN for {name}', resetBody: 'Also clears a lock after wrong PINs.', newPin: 'New PIN', confirmPin: 'Confirm PIN', pinMismatch: 'The PINs do not match.',
    reasonOpt: 'Reason', revokeTitle: 'Revoke the badge of {name}', revokeBody: 'The badge is refused at sign-in at once and open badge sessions end.',
    issuedTitle: 'Badge issued', issuedBody: 'Print it now: the code is not shown again. Reprinting later means issuing a new badge.', code: 'Badge code',
    qrAlt: 'Badge QR code for {name}', done: 'Done', saved: 'Saved.',
  },
};
