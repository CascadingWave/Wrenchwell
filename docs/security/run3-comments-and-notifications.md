# Run 3 - Comments, mentions and notifications

**Applies to:** build at `344590d`. **Requirements:** WOM-58, E4-COMMENTS, PEN-31, WRQ-06; Functional Spec Comments v1.
**Forks:** F39, F76 to F83, F88, F89. Code: `backend/src/Wrenchwell.Modules.Work/CommentService.cs`, `CommentMentions.cs`,
`CommentNotices.cs`, `CommentViews.cs`, `ContactMailSender.cs`; routes in
`backend/src/Wrenchwell.Api/Endpoints/CommentEndpoints.cs`.

## 1. One comment service

Requests and work orders share one `app.comment` table and one service (F76). There is no delete route. A body edit is
allowed only to the author inside `comments.edit_window_minutes` (15) and keeps the prior text as a revision
(`comment_revision`, written in the same transaction; the database refuses an edit without it, WW001). Comments on a
Closed order are separate after-seal rows: they never change the order, its version, its signatures or the audit chain,
and they cannot be edited (`tg_comment_no_edit_after_seal`, M040; F80). A comment is never a correction.

## 2. Who sees what

- Comments are **internal by default**. Visibility changes one way only: internal to "visible to requester", by the
  author or `comments.administer` (`VisibilityAsync`). A requester-visible comment cannot be made internal again
  (`visibility_one_way`). On a safety-flagged subject the change needs an explicit confirmation.
- Requester paths (status page, the requester's own view) filter on the server query: only posted, requester-visible
  comments, author shown as "You" or "Maintenance team" (`PublicIntakeService.PublicViewAsync`, F78).
- The Operator role reads requester-visible comments on its own requests but does not post (R-15 kept over Comments spec
  11; SF-28).
- Hidden comments: most people see a placeholder; holders of `comments.administer` see the text and the revisions.
- A thread on a subject the caller cannot see answers 404 like the subject itself.

## 3. Mentions: candidate filtering by view right

- Candidates (`GET /comments/mention-candidates`) are active users of the organization who can view the subject at its
  site now: `work_orders.view` for an order; for a request, `requests.triage` or `audit.view` (`CommentMentions.cs`).
  Access is evaluated through `IAccessEvaluator`, including roles held through teams. People come first, then roles.
- Every mentioned id is checked again when the comment is posted. Any invalid mention - another organization's user, a
  person outside the site, a deactivated person, an unknown role - answers **one generic 422 `mention_not_allowed`**
  whatever the reason, so mentions cannot be used to probe users across sites or organizations.
- A mentioned role expands to its members who can view the subject (direct and team members, de-duplicated), capped at
  `comments.role_expansion_cap` (25). At most `comments.mentions_max` (10) mentions per comment
  (`too_many_mentions`). Body length is min(`comments.body_max_chars`, 4000).
- Requesters cannot mention anyone.

## 4. Notices

Types: `comment_mentioned`, `comment_on_assigned`, `comment_requester_visible`, `comment_requester_reply`,
`comment_safety` (`CommentNotices.cs`, through the existing `INotifier`).

| Rule | As built |
|---|---|
| Internal text never in email | email and in-app notices for internal comments carry the record, the author and a link only, never the text |
| Requester-visible text | the requester email carries an excerpt of a posted, requester-visible comment only; the query itself filters out internal and hidden comments (`ContactMailSender`, event `comment`) |
| Author | never told about their own comment |
| Digest window | one comment notice per record per person per `comments.digest_window_minutes` (10) across the five types; the first wins, later ones are covered by it |
| Mention rate | mention notices beyond `comments.mention_rate_per_hour` (30) per author are **held**: the comment saves, the mention row keeps `notified_at` empty, the hold is logged. Nothing sends held mentions later |
| Audit | each mention notice writes `comments.comment.mention_notified` (actor system) |
| Requester email | the anonymous contact is told through the request's email outbox, with the daily cap `intake.notices_per_request_per_day` (5); further changes collapse into one digest |
| Push | no push notifications are built; the notification settings page says so (F50) |

## 5. Comment files

Staged through the file service and bound to the subject and the uploader (F81). Photos are JPEG or PNG by content with
metadata stripped and the sender's file name dropped; HEIC and WebP are refused with the D6 message. Each download is
audited `comments.attachment.downloaded` and served with the same headers as other order files. Anonymous replies cannot
attach.

## 6. Moderation

Hide (`POST /comments/{id}/hide`): `comments.administer`, or the author inside the edit window; a reason is required;
the row and text stay. Unhide: `comments.administer` with a reason; the prior visibility comes back. Both are audited.
Supervisor/Approver holds `comments.administer` in **new** organizations only (F83); existing organizations need an
administrator to grant it. Procedure: [comment moderation runbook](../runbooks/comment-moderation.md).

## 7. Not built or limited

- Per-author and per-tenant comment **post** rate limits (Comments spec 5 C1) are not built (F88). Only mention notices
  are rate limited.
- Held mention notices are never sent later.
- `memberCount` on role candidates is not returned.
- "Visible to requester" is shown disabled on an order with no requester, not absent (F89).
