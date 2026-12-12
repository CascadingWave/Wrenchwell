import { WRQ_COMMENT_FORM } from '../requests/form-keys';

/**
 * Form keys of the shared comment thread scr-cmt-thread (UX1 OF1: one constant per form). The composer keeps the key the
 * R3a panel used (requests/form-keys WRQ_COMMENT_FORM, 'cmt-thread', the mockup's data-ww-form): one key on every screen
 * that embeds the thread. The per-comment dialogs the mockup does not draw use names in the same pattern. Every Cancel of
 * one of these forms clears its key in the unsaved-changes tracker.
 */
export const CMT_THREAD_FORM = WRQ_COMMENT_FORM;
/** R5b: the author's edit inside the window (C2). */
export const CMT_EDIT_FORM = 'cmt-edit';
/** R5b: hide and unhide with a reason (C4, C5). */
export const CMT_HIDE_FORM = 'cmt-hide';
export const CMT_UNHIDE_FORM = 'cmt-unhide';

/** Every comment form key (the composer's key is also in WRQ_FORM_KEYS; the others are new and unique). */
export const CMT_FORM_KEYS: readonly string[] = [CMT_THREAD_FORM, CMT_EDIT_FORM, CMT_HIDE_FORM, CMT_UNHIDE_FORM];
