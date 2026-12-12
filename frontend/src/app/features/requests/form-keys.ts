/**
 * Form keys of the request screens (UX1 OF1: one constant per form, never repeated as a string elsewhere). Each is the
 * data-ww-form of its mockup (scr-wrq-public-form, -staff-add, -intake-admin) or, for forms the mockups do not draw, a
 * name in the same pattern. Every Cancel of one of these forms clears its key in the unsaved-changes tracker.
 */
export const WRQ_PUBLIC_FORM = 'wrq-public-form';
export const WRQ_STAFF_ADD_FORM = 'wrq-staff-add';
export const WRQ_INTAKE_ADMIN_FORM = 'wrq-intake-admin';
export const WRQ_INTAKE_CREATE_FORM = 'wrq-intake-create';
export const WRQ_INTAKE_ROTATE_FORM = 'wrq-intake-rotate';
export const WRQ_INTAKE_EXTEND_FORM = 'wrq-intake-extend';
/** R2b: the filter form of scr-wrq-queue (role="search", not tracked for unsaved changes). */
export const WRQ_QUEUE_FILTER_FORM = 'wrq-queue-filter';
/** R2b: scr-wrq-category-form (WRQ-11). */
export const WRQ_CATEGORY_FORM = 'wrq-category-form';
/** R2b: the site default queue and the add-rule form of the request routing page (WRQ-10; the mockups do not draw it). */
export const WRQ_SITE_QUEUE_FORM = 'wrq-site-queue';
export const WRQ_ROUTING_RULE_FORM = 'wrq-routing-rule';

/** R3a: scr-wrq-convert (WRQ-13, WOM-01 AC1). */
export const WRQ_CONVERT_FORM = 'wrq-convert';
/** R3a: the Add information form of scr-wrq-public-status (WRQ-08; the UI spec's data-ww-form). */
export const WRQ_PUBLIC_REPLY_FORM = 'wrq-public-reply';
/** R3b carry-in: the "Send me the link again" form of scr-wrq-public-status (asks for the email on the report). */
export const WRQ_PUBLIC_RESEND_FORM = 'wrq-public-resend';
/** R3a: the decision dialogs of scr-wrq-detail; the first four are the UI spec's data-ww-form names. */
export const WRQ_ASK_FORM = 'wrq-ask-info';
export const WRQ_DECLINE_FORM = 'wrq-decline';
export const WRQ_DUPLICATE_FORM = 'wrq-duplicate';
export const WRQ_SPAM_FORM = 'wrq-spam';
/** R3a: the reason dialogs the mockups do not draw (restore, discard, reopen, unmerge, reject decline, remove safety flag). */
export const WRQ_RESTORE_FORM = 'wrq-restore';
export const WRQ_DISCARD_FORM = 'wrq-discard';
export const WRQ_REOPEN_FORM = 'wrq-reopen';
export const WRQ_UNMERGE_FORM = 'wrq-unmerge';
export const WRQ_REJECT_DECLINE_FORM = 'wrq-reject-decline';
export const WRQ_UNFLAG_FORM = 'wrq-unflag-safety';
/** R3a: the comment composer of the request detail (scr-cmt-thread's data-ww-form) and the signed-in requester's reply. */
export const WRQ_COMMENT_FORM = 'cmt-thread';
export const WRQ_OWNER_REPLY_FORM = 'wrq-owner-reply';

/** Every request form key (unique; the work order keys never reuse one of these). */
export const WRQ_FORM_KEYS: readonly string[] = [
  WRQ_PUBLIC_FORM, WRQ_STAFF_ADD_FORM, WRQ_INTAKE_ADMIN_FORM, WRQ_INTAKE_CREATE_FORM, WRQ_INTAKE_ROTATE_FORM, WRQ_INTAKE_EXTEND_FORM,
  WRQ_QUEUE_FILTER_FORM, WRQ_CATEGORY_FORM, WRQ_SITE_QUEUE_FORM, WRQ_ROUTING_RULE_FORM,
  WRQ_CONVERT_FORM, WRQ_PUBLIC_REPLY_FORM, WRQ_PUBLIC_RESEND_FORM, WRQ_ASK_FORM, WRQ_DECLINE_FORM, WRQ_DUPLICATE_FORM, WRQ_SPAM_FORM, WRQ_RESTORE_FORM,
  WRQ_DISCARD_FORM, WRQ_REOPEN_FORM, WRQ_UNMERGE_FORM, WRQ_REJECT_DECLINE_FORM, WRQ_UNFLAG_FORM, WRQ_COMMENT_FORM, WRQ_OWNER_REPLY_FORM,
];
