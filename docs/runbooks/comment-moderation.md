# Runbook: hiding and unhiding comments

**Applies to:** installed and hosted editions, from Run 3 (build `344590d`). **Who:** holders of `comments.administer`
at the subject's site (Administrator; Supervisor/Approver in organizations created after Run 3 R5b - in older
organizations an administrator grants it). An author may hide their own comment inside the edit window
(`comments.edit_window_minutes`, default 15 minutes). **Walk record:** not yet walked. Background:
[comments and notifications](../security/run3-comments-and-notifications.md).

Comments are never deleted. Hiding keeps the row and the text; the audit trail keeps the original.

## When to hide

- Personal data that should not be there (a phone number, a health detail) in a comment.
- Abusive or off-topic text.
- A comment made visible to the requester by mistake: visibility cannot be switched back to internal, so hide it.

A comment is never a correction of a Closed work order. To correct a record, file an addendum
([work-order-records.md](work-order-records.md) section 3).

## Hide

1. Open the request or work order; the comment thread is on the request detail, the work order's Details tab and the work
   screen.
2. On the comment, **Hide**. Give the reason (required). **Hide comment**.
3. People without `comments.administer` now see that it was hidden, by whom and why, but not the text. A requester no
   longer sees it on the status page. Holders of `comments.administer` still see the text and its earlier versions.
Audit `comments.comment.hidden` (with `by_author` when the author hid it).

## Unhide

1. On the hidden comment, **Unhide** (only `comments.administer`). Give the reason. **Unhide comment**.
2. The comment comes back with its earlier visibility. If it was visible to the requester, the requester sees it again.
Audit `comments.comment.unhidden`.

## Limits

- A hidden comment cannot change visibility (409).
- Notices already sent are not recalled. Internal comment text is never in an email; a requester-visible comment's
  excerpt may already be in the requester's mailbox.
- There is no rate limit on posting comments (F88). Repeated abuse by a signed-in person is handled by their access, not
  by hiding alone.
