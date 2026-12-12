# Runbook: public request links - rotate or switch off a link, a spam wave, restoring a request marked spam

**Applies to:** installed and hosted editions, from Run 3 (build `344590d`). **Who:** an organization administrator
holding `requests.administer` on all sites (link settings, restore), and reviewers holding `requests.spam` (mark spam).
The installation's IT person helps only with the network items in section 2. **Walk record:** not yet walked; add a row
to [walk-records.md](walk-records.md) when it is. Background: [public intake security notes](../security/run3-public-intake.md).

Nothing in these steps deletes a request. A request marked spam is removed only later by the retention purge, with a
dry run and a second person's approval.

## 1. Rotate or switch off a public link

Where: menu **Public request link** (`/settings/requests/intake`). API: `/api/v1/admin/requests/intake-links`
(`backend/src/Wrenchwell.Api/Endpoints/RequestEndpoints.cs`).

**Switch it off (reversible).**
1. Open the link and choose **Switch off link**. Give a reason if you can; it goes into the audit trail.
2. Anyone opening the link (or scanning its QR) now sees the neutral "not available" page. Nothing is created.
3. To switch it back on, choose **Enable link**. It is refused until the link has a designated reviewer, a different
   fallback reviewer, an emergency notice, a passed mail test send and a default request queue for the site; the
   message lists what is missing.
Audit: `requests.intakelink.disabled` / `requests.intakelink.enabled`.

**Rotate (the old link and every printed QR code stop working).** Use this when the link has leaked or is being abused.
1. Open the link and choose **Rotate link**.
2. Grace period: leave **0** (the default) so the old link stops at once. Give days (at most the rule value intake.rotation_grace_days_max, default 30, settable 1-90) only if posters cannot
   be replaced in time; a reason is then required. During the grace the old link keeps working.
3. Copy or print the new link and its QR code **now**. The full link and QR are shown only once; they are not stored
   (only a hash is). If you miss it, rotate again.
4. Replace the posters and stickers.
Audit: `requests.intakelink.rotated` on the old and the new link; `requests.intakelink.qr_printed` when the QR is fetched.

**Expiry.** **Change expiry** sets a new end date; an expired link becomes enabled again. A job expires links whose date
has passed (`requests.intakelink.expired`).

**Automatic switch-off.** When a designated or fallback reviewer is deactivated and the link no longer has both, the
system switches the link off and audits it with `by_system`. Set new reviewers, then enable it.

## 2. A spam wave on a public link

Signs: many New or Held requests from one link in a short time; repeated "Too many reports were sent from here" answers.

1. **Contain.** Switch the link off (section 1). If the link itself has leaked (posted online), rotate it with no grace.
2. **Tighten the limits of that link** if it must stay on. The link's own limits are set through the API only (the
   settings page keeps them but has no fields for them): `PUT /api/v1/admin/requests/intake-links/{id}` with the whole
   link body plus `ratePerIpHour`, `ratePerLinkHour`, `ratePerContactDay`, `safetyBypassPerLinkHour`,
   `safetyBypassPerContactDay` (null = the rule value). Allowed ranges are in Requests spec section 6; values outside
   them are refused. A change applies within one minute (the limit cache).
3. **Hold unknown contacts.** Tick "Hold submissions from unknown contacts until a reviewer approves" on the link so confirmed reports from new email
   addresses land in Held, visible only to the fallback reviewer and administrators.
4. **Clear the queue.** In **Requests** (`/requests`), open each spam request and choose **Mark spam** (reason required).
   For Held requests use **Discard held request**. There is no bulk spam action. The sender gets no notice.
   A safety-flagged request cannot be marked spam: acknowledge it, or remove the safety flag with a reason first, then
   decide.
5. **Network help (IT person).** The per-address limits work on real client addresses only when `Web:TrustedProxies`
   lists the reverse proxy. Rate-limit counters are kept in the API process: restarting the API clears them (do not
   restart to "fix" a wave), and two API instances count separately. Blocking an address range at the proxy or firewall
   is the licensee's tool; Wrenchwell stores no client address for public reports.
6. **Afterwards.** Record what happened in the incident record ([incident.md](incident.md)); re-enable the link when the
   wave has passed.

What not to do: do not change rule data to zero, do not delete anything, do not mark a safety concern as spam.

## 3. Restore a request marked spam

Who: `requests.administer` at the request's site.

1. **Requests**, tab **Spam** (shown to holders of `requests.spam` or `requests.administer`).
2. Open the request and choose **Restore from spam**. A reason is required.
3. The request returns to **New** in the triage queue. Audit: `requests.request.spam_restored`.
4. A request can be restored only until the retention purge removes it (spam policy `requests.spam_retention_days`,
   default 30 days from the marking, then purge by dry run, approval and execution in Records). After the purge only
   the audit row remains; it cannot be restored.
5. After a restore the request's purge stamp is set to "never eligible": if it is marked spam again later it is kept, not
   purged (fail safe).

## 4. Check

- Audit trail, filter entity `intake_link` or `work_request`, shows each step above.
- The public page of a switched-off or rotated link answers the neutral "not available" page.
