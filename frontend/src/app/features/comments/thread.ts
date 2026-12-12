import { ChangeDetectionStrategy, Component, DestroyRef, ElementRef, computed, effect, inject, input, output, signal, untracked } from '@angular/core';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { cm5 } from '../../core/strings/comments-r5b';
import { rq3 } from '../../core/strings/requests-r3a';
import { w5 } from '../../core/strings/work-orders-r5a';
import { DirtyTracker } from '../../shell/dirty';
import { Saved } from '../../shell/feedback';
import { WRQ_OWNER_REPLY_FORM } from '../requests/form-keys';
import { shortDateTime } from '../requests/models';
import { COMMENT_MAX } from '../requests/models-r3a';
import { uuidv7 } from '../work-orders/client-id';
import { WoDialog } from '../work-orders/dialog';
import { problemCode } from '../work-orders/models';
import { PHOTO_ACCEPT, photoAllowed } from '../work-orders/models-r4b';
import { OpApi } from '../work-orders/op-api';
import { CMT_EDIT_FORM, CMT_HIDE_FORM, CMT_THREAD_FORM, CMT_UNHIDE_FORM } from './form-keys';
import {
  CommentAttachmentView, CommentRevision, CommentView, MENTION_REFUSED, MentionCandidate, PickedMention, SEALED_NOTE, SubjectType, Visibility, actionsOf, canEdit,
  ThreadInfo, candidateName, commentBody, confirmSteps, editMinutesLeft, failureKind, hiddenLine, isEdited, isHidden, listOf, mentionQuery, mentionsInText, threadOf, visibilityLabel,
} from './models-r5b';

let seq = 0;

/** At most 8 typeahead results (spec 6). */
const PICKER_MAX = 8;
/** A query longer than this is prose, not a name: no request is sent. */
const QUERY_MAX = 40;
/** Typeahead pause before asking the server, in milliseconds. */
const PICKER_DELAY_MS = 150;
/** How often the minutes left to edit are re-read, in milliseconds. */
const TICK_MS = 30_000;
/** Kept-draft lifetime (the same as the idle-timeout drafts, core/drafts.ts C-04). */
const DRAFT_TTL_MS = 30 * 60_000;

/** One photo chosen in the composer: staged upload (H3), then its file id goes in attachmentIds. */
interface StagedFile {
  key: string;
  file: File;
  state: 'uploading' | 'attached' | 'not_attached' | 'refused';
  fileId: string | null;
  message: string | null;
}

type Confirm = { step: 1 | 2; target: 'post' | CommentView };
type ReasonDialog = { kind: 'hide' | 'unhide'; comment: CommentView };

/**
 * scr-cmt-thread (SCR-CMT-001; Comments spec 4-13; contract F76-F81 "Frontend"): the shared comment thread of
 * scr-wrq-detail, scr-wom-detail and scr-wom-execute. A region "Comments (n)", oldest first, each comment with the author,
 * the time, the visibility in words (never a colour alone), "Edited", "After close", its photos; a hidden comment reads
 * "Comment hidden by <name>, <time>, <reason>" without its text (administrators also see the text and can unhide). The
 * composer at the foot is Internal by default (R-11); "Visible to requester" asks first, and once more on a safety-flagged
 * subject (WOM-60-AC2); "@" opens the mention picker (2 characters, 8 results, from the server: only people who can see
 * the record); photos are JPEG or PNG through the staged upload (HEIC refused with the D6 message). A lost connection
 * keeps the text with Retry and in the tab's draft store (WOM-57-AC2); a retry sends the same client id, so one comment
 * exists. Per comment: Edit (the author inside the window), Make visible to requester (one way), Hide and Unhide with a
 * reason, View earlier versions (administrators and auditors). On a closed order the composer carries the sealed-record
 * sentence (F80). The signed-in requester sees only what the server lists for them and the R3a reply form.
 */
@Component({
  selector: 'ww-cmt-thread',
  imports: [WoDialog],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    :host{display:block;min-width:0;max-width:100%}
    p,li,h2,h3,legend,label{overflow-wrap:anywhere}
    .ww-chip{white-space:normal;max-width:100%;overflow-wrap:anywhere}
    .ww-cmt-list{list-style:none;padding:0;margin:0 0 var(--ww-s3);display:grid;gap:var(--ww-s3)}
    .ww-cmt-list>li{border:1px solid var(--ww-border);border-radius:var(--ww-r1,4px);padding:var(--ww-s3);min-width:0}
    .ww-cmt-head{display:flex;flex-wrap:wrap;gap:var(--ww-s1) var(--ww-s2);align-items:center;margin:0 0 var(--ww-s1)}
    .ww-cmt-body{margin:0;white-space:pre-wrap;overflow-wrap:anywhere}
    .ww-cmt-files{list-style:none;padding:0;margin:var(--ww-s2) 0 0;display:flex;flex-wrap:wrap;gap:var(--ww-s2)}
    .ww-cmt-files li{min-width:0;overflow-wrap:anywhere}
    .ww-cmt-acts{display:flex;flex-wrap:wrap;gap:var(--ww-s2);margin-top:var(--ww-s2);align-items:center}
    .ww-cmt-form textarea{width:100%;box-sizing:border-box;max-width:100%}
    .ww-cmt-form fieldset{min-width:0}
    .ww-cmt-picker{border:1px solid var(--ww-border);border-radius:var(--ww-r1,4px);background:var(--ww-surface);margin:var(--ww-s1) 0;padding:var(--ww-s1) 0;max-width:100%}
    .ww-cmt-opt{display:flex;flex-wrap:wrap;gap:0 var(--ww-s2);align-items:center;min-height:44px;padding:0 var(--ww-s3);cursor:pointer;overflow-wrap:anywhere}
    .ww-cmt-opt[aria-selected="true"]{background:var(--ww-tint);outline:2px solid var(--ww-focus);outline-offset:-2px}
    .ww-cmt-meta{color:var(--ww-mid);font-size:.875rem}
    .ww-cmt-file{display:none}
    .ww-cmt-staged{list-style:none;padding:0;margin:var(--ww-s2) 0 0}
    .ww-cmt-staged li{border-top:1px solid var(--ww-border);padding:var(--ww-s2) 0;min-width:0}
    .ww-cmt-staged p{margin:0 0 var(--ww-s1);display:flex;flex-wrap:wrap;gap:var(--ww-s1) var(--ww-s2);align-items:center}
    .ww-formfoot,.ww-actions{flex-wrap:wrap}
    .ww-cmt-rev{list-style:none;padding:0;margin:0 0 var(--ww-s3);display:grid;gap:var(--ww-s2)}
  `],
  template: `
    <section class="ww-card ww-cmt" [attr.aria-labelledby]="ids + '-h'">
      <h2 [id]="ids + '-h'">{{ heading() }}</h2>
      @if (requesterView()) { <p class="ww-hint">{{ r.requesterHint }}</p> }
      @if (safety() && canCompose()) {
        <div class="ww-banner ww-banner--hold" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9650;</span>
          <div><h3>{{ s.safetyTitle }}</h3><p>{{ s.safetyBody }}</p></div></div>
      }
      @if (loadError(); as e) {
        @if (e.kind === 'denied') {
          <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
            <div><h3>{{ s.deniedTitle }}</h3><p>{{ s.deniedBody }}</p></div></div>
        } @else {
          <div class="ww-banner" [class.ww-banner--unavailable]="e.kind === 'unavailable'" [class.ww-banner--error]="e.kind !== 'unavailable'" role="alert">
            <span class="ww-banner-ico" aria-hidden="true">&#9888;</span>
            <div><h3>{{ e.kind === 'unavailable' ? s.unavailableTitle : s.loadFailed }}</h3>@if (e.kind === 'unavailable') { <p>{{ s.unavailableBody }}</p> }
              <div class="ww-actions"><button type="button" class="ww-btn" (click)="load()">{{ s.tryAgain }}</button></div></div></div>
        }
      }

      @if (sorted().length) {
        <ol class="ww-cmt-list">
          @for (m of sorted(); track m.id) {
            <li>
              @if (hidden(m)) {
                <p class="ww-cmt-head"><b>{{ hiddenText(m) }}</b> <span class="ww-chip ww-chip--neutral">{{ s.hiddenChip }}</span></p>
                @if ((m.textVisible ?? administer()) && m.body) { <p class="ww-muted">{{ s.hiddenText }}</p><p class="ww-cmt-body">{{ m.body }}</p> }
              } @else {
                <p class="ww-cmt-head"><b>{{ author(m) }}</b> <time [attr.datetime]="m.postedAt">{{ when(m.postedAt) }}</time>
                  <span class="ww-chip" [class.ww-chip--info]="m.visibility === 'requester'" [class.ww-chip--neutral]="m.visibility !== 'requester'">{{ visLabel(m.visibility) }}</span>
                  @if (edited(m)) { <span class="ww-chip ww-chip--neutral">{{ s.edited }}</span> }
                  @if (m.afterSeal) { <span class="ww-chip ww-chip--neutral">{{ s.afterClose }}</span> }</p>
                @if (editing() === m.id) {
                  <form class="ww-form ww-cmt-form" [attr.data-ww-form]="editKey" [attr.aria-label]="s.editLabel" novalidate (submit)="$event.preventDefault(); saveEdit(m)">
                    <div class="ww-field" [class.is-invalid]="!!editError()"><label [for]="ids + '-ed'">{{ s.editField }} <span class="ww-req">{{ c.req }}</span></label>
                      <textarea class="ww-input" [id]="ids + '-ed'" rows="3" [attr.maxlength]="max" [value]="editText()" (input)="editText.set($any($event.target).value)"
                        [attr.aria-invalid]="!!editError()" [attr.aria-describedby]="ids + '-ed-h ' + ids + '-ed-e'"></textarea>
                      <span class="ww-hint" [id]="ids + '-ed-h'">{{ minutesLeftText(m) }}</span>
                      @if (editError()) { <span class="ww-error" [id]="ids + '-ed-e'" role="alert">{{ editError() }}</span> }</div>
                    <div class="ww-formfoot">
                      <button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ s.save }}</button>
                      <button class="ww-btn" type="button" (click)="cancelEdit()">{{ s.cancel }}</button>
                    </div>
                  </form>
                } @else {
                  <p class="ww-cmt-body">{{ m.body }}</p>
                }
                @if (m.attachments?.length) {
                  <ul class="ww-cmt-files" [attr.aria-label]="s.files">
                    @for (a of m.attachments!; track $index) {
                      <li>@if (!a.held && fileUrl(a); as u) { <a [href]="u" target="_blank" rel="noopener">{{ fileName(a) }}</a> } @else { <span>{{ fileName(a) }}</span> }
                        @if (a.held) { <span class="ww-chip ww-chip--neutral">{{ s.held }}</span> }</li>
                    }
                  </ul>
                }
              }
              @if (!requesterView() && editing() !== m.id) {
                @let acts = itemActions(m);
                @if (acts.length) {
                  <div class="ww-cmt-acts">
                    @for (a of acts; track a) {
                      @switch (a) {
                        @case ('edit') { <button type="button" class="ww-btn" (click)="startEdit(m)">{{ s.edit }}</button><span class="ww-hint">{{ minutesLeftText(m) }}</span> }
                        @case ('make_visible') { <button type="button" class="ww-btn" [disabled]="busy()" (click)="askVisible(m)">{{ s.makeVisible }}</button> }
                        @case ('hide') { <button type="button" class="ww-btn" (click)="openReason('hide', m)">{{ s.hide }}</button> }
                        @case ('unhide') { <button type="button" class="ww-btn" (click)="openReason('unhide', m)">{{ s.unhide }}</button> }
                        @case ('revisions') { <button type="button" class="ww-btn" (click)="openRevisions(m)">{{ s.revisions }}</button> }
                      }
                    }
                  </div>
                }
              }
            </li>
          }
        </ol>
      } @else if (loaded()) {
        <div class="ww-empty"><h3>{{ r.empty }}</h3>@if (canCompose()) { <p>{{ r.emptyBody }}</p> }</div>
      } @else if (!loadError()) {
        <div role="status" aria-live="polite"><div class="ww-progress"><i></i></div><div class="ww-loading">{{ s.loading }}</div></div>
      }

      @if (actionError(); as e) { <p class="ww-error" role="alert">{{ e }}</p> }

      @if (canCompose()) {
        <form class="ww-form ww-cmt-form" [attr.data-ww-form]="commentKey" [attr.aria-label]="r.formLabel" novalidate (submit)="$event.preventDefault(); post()">
          @if (draftRestored()) { <p class="ww-hint" role="status">{{ s.draftRestored }}</p> }
          <div class="ww-field" [class.is-invalid]="!!bodyError()"><label [for]="ids + '-b'">{{ r.body }} <span class="ww-req">{{ c.req }}</span></label>
            <textarea class="ww-input" [id]="ids + '-b'" rows="3" [attr.maxlength]="max" [value]="body()" (input)="typed($event)" (keydown)="pickerKey($event)"
              (blur)="blurred()" [attr.aria-invalid]="!!bodyError()" [attr.aria-describedby]="ids + '-b-h ' + ids + '-b-e ' + ids + '-pk-s'"
              [attr.aria-controls]="options().length ? ids + '-pk' : null" [attr.aria-activedescendant]="options().length ? ids + '-pk-' + active() : null"></textarea>
            <span class="ww-hint" [id]="ids + '-b-h'">{{ s.bodyHint }}</span>
            @if (bodyError()) { <span class="ww-error" [id]="ids + '-b-e'">{{ bodyError() }}</span> }</div>
          @if (query() !== null) {
            @if (options().length) {
              <div role="listbox" class="ww-cmt-picker" [id]="ids + '-pk'" [attr.aria-label]="s.pickerLabel">
                @for (o of options(); track o.kind + o.id; let i = $index) {
                  <div role="option" class="ww-cmt-opt" [id]="ids + '-pk-' + i" [attr.aria-selected]="i === active()"
                    (mousedown)="$event.preventDefault()" (click)="pick(o)">{{ optionName(o) }} @if (optionMeta(o); as mt) { <span class="ww-cmt-meta">{{ mt }}</span> }</div>
                }
              </div>
              <p class="ww-hint">{{ s.pickerHint }}</p>
            } @else if (pickerDone()) {
              <p class="ww-hint">{{ noMatch() }}</p>
            }
          }
          <span class="ww-sr" [id]="ids + '-pk-s'" aria-live="polite">{{ pickerStatus() }}</span>
          <fieldset class="ww-field"><legend>{{ r.who }} <span class="ww-req">{{ c.req }}</span></legend>
            <div class="ww-radio"><input type="radio" [id]="ids + '-v-i'" [name]="ids + '-v'" value="internal" [checked]="visibility() === 'internal'" (change)="visibility.set('internal')" />
              <label [for]="ids + '-v-i'">{{ r.internal }}</label></div>
            <div class="ww-radio"><input type="radio" [id]="ids + '-v-r'" [name]="ids + '-v'" value="requester" [checked]="visibility() === 'requester'" [disabled]="!requesterOk()"
              (change)="visibility.set('requester')" [attr.aria-describedby]="requesterOk() ? null : ids + '-v-n'" />
              <label [for]="ids + '-v-r'">{{ r.visible }}</label></div>
            <span class="ww-hint">{{ r.whoHint }}</span>
            @if (!requesterOk()) { <span class="ww-hint" [id]="ids + '-v-n'">{{ s.noRequester }}</span> }</fieldset>
          <div class="ww-field">
            <input class="ww-cmt-file" type="file" [id]="ids + '-f'" [accept]="photoAccept" multiple [attr.aria-label]="s.attach" tabindex="-1" (change)="chosen($event)" />
            <div class="ww-actions"><button type="button" class="ww-btn" (click)="pickFile()">{{ s.attach }}</button></div>
            <span class="ww-hint">{{ s.attachHint }}</span>
            @if (photoRefusedNotice()) { <span class="ww-error" role="alert">{{ photoMessage }}</span> }
            @if (staged().length) {
              <ul class="ww-cmt-staged" [attr.aria-label]="s.filesLabel">
                @for (f of staged(); track f.key) {
                  <li><p><span>{{ f.file.name }}</span>
                    <span [class]="'ww-chip ' + (f.state === 'attached' ? 'ww-chip--success' : f.state === 'uploading' ? 'ww-chip--info' : 'ww-chip--danger')">{{ fileState(f) }}</span></p>
                    @if (f.message) { <p class="ww-hint">{{ f.message }}</p> }
                    <div class="ww-actions">
                      @if (f.state === 'not_attached') { <button type="button" class="ww-btn" [attr.aria-label]="named(s.retryFile, f)" (click)="upload(f)">{{ s.retry }}</button> }
                      <button type="button" class="ww-btn" [attr.aria-label]="named(s.remove, f)" (click)="removeFile(f)">{{ c.remove }}</button>
                    </div></li>
                }
              </ul>
            }
          </div>
          @if (sealedNow()) { <p class="ww-hint">{{ sealedNote }}</p> }
          @if (failed()) {
            <p role="status">{{ s.notSent }} <button type="button" class="ww-btn" [disabled]="busy()" (click)="retryPost()">{{ s.retry }}</button></p>
          }
          @if (postError(); as e) {
            <div class="ww-banner ww-banner--error" role="alert" [id]="ids + '-err'" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
              <div><h3>{{ r.notPostedTitle }}</h3><p>{{ e }}</p></div></div>
          }
          <div class="ww-formfoot">
            <button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ r.post }}</button>
            <button class="ww-btn" type="button" (click)="cancel()">{{ s.cancel }}</button>
          </div>
        </form>
      } @else if (readOnly()) {
        <p><span class="ww-chip ww-chip--info">{{ s.readOnly }}</span></p>
      }

      @if (canReply()) {
        <form class="ww-form ww-cmt-form" [attr.data-ww-form]="replyKey" [attr.aria-label]="r.replyLabel" novalidate (submit)="$event.preventDefault(); reply()">
          <div class="ww-field" [class.is-invalid]="!!bodyError()"><label [for]="ids + '-r'">{{ r.reply }} <span class="ww-req">{{ c.req }}</span></label>
            <textarea class="ww-input" [id]="ids + '-r'" rows="3" [attr.maxlength]="max" [value]="body()" (input)="body.set($any($event.target).value)"
              [attr.aria-invalid]="!!bodyError()" [attr.aria-describedby]="ids + '-r-h ' + ids + '-r-e'"></textarea>
            <span class="ww-hint" [id]="ids + '-r-h'">{{ r.replyHint }}</span>
            @if (bodyError()) { <span class="ww-error" [id]="ids + '-r-e'">{{ bodyError() }}</span> }</div>
          @if (failed()) { <p role="status">{{ s.notSent }} <button type="button" class="ww-btn" [disabled]="busy()" (click)="reply()">{{ s.retry }}</button></p> }
          @if (postError(); as e) {
            <div class="ww-banner ww-banner--error" role="alert" [id]="ids + '-err'" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
              <div><h3>{{ r.notPostedTitle }}</h3><p>{{ e }}</p></div></div>
          }
          <div class="ww-formfoot"><button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ r.replyButton }}</button></div>
        </form>
      }
    </section>

    @if (confirming(); as cf) {
      @if (cf.step === 1) {
        <ww-wo-dialog [heading]="r.confirmTitle" [intro]="s.confirmBody" (dismissed)="keepInternal()">
          <div class="ww-dialog-actions">
            <button class="ww-btn" type="button" (click)="keepInternal()">{{ r.keepInternal }}</button>
            <button class="ww-btn ww-btn--primary" type="button" [disabled]="busy()" (click)="confirmed()">{{ cf.target === 'post' ? r.postVisible : s.makeVisibleButton }}</button>
          </div>
        </ww-wo-dialog>
      } @else {
        <ww-wo-dialog [heading]="s.safetyConfirmTitle" [intro]="s.safetyConfirmBody" (dismissed)="keepInternal()">
          <div class="ww-dialog-actions">
            <button class="ww-btn" type="button" (click)="keepInternal()">{{ r.keepInternal }}</button>
            <button class="ww-btn ww-btn--primary" type="button" [disabled]="busy()" (click)="confirmed()">{{ s.safetyConfirmButton }}</button>
          </div>
        </ww-wo-dialog>
      }
    }

    @if (reasonDlg(); as d) {
      <ww-wo-dialog [heading]="d.kind === 'hide' ? s.hideTitle : s.unhideTitle" [intro]="d.kind === 'hide' ? s.hideIntro : s.unhideIntro" (dismissed)="closeReason()">
        <form class="ww-form" [attr.data-ww-form]="d.kind === 'hide' ? hideKey : unhideKey" [attr.aria-label]="d.kind === 'hide' ? s.hideTitle : s.unhideTitle" novalidate
          (submit)="$event.preventDefault(); saveReason(d)">
          <div class="ww-field" [class.is-invalid]="!!reasonError()"><label [for]="ids + '-rs'">{{ s.reason }} <span class="ww-req">{{ c.req }}</span></label>
            <textarea class="ww-input" [id]="ids + '-rs'" rows="3" maxlength="1000" [value]="reasonText()" (input)="reasonText.set($any($event.target).value)"
              [attr.aria-invalid]="!!reasonError()" [attr.aria-describedby]="ids + '-rs-h ' + ids + '-rs-e'"></textarea>
            <span class="ww-hint" [id]="ids + '-rs-h'">{{ s.reasonHint }}</span>
            @if (reasonError()) { <span class="ww-error" [id]="ids + '-rs-e'" role="alert">{{ reasonError() }}</span> }</div>
          <div class="ww-dialog-actions">
            <button class="ww-btn" type="button" (click)="closeReason()">{{ s.cancel }}</button>
            <button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ d.kind === 'hide' ? s.hideButton : s.unhideButton }}</button>
          </div>
        </form>
      </ww-wo-dialog>
    }

    @if (revisionsOf(); as rv) {
      <ww-wo-dialog [heading]="s.revisionsTitle" (dismissed)="revisionsOf.set(null)">
        @if (revisionsError()) { <p class="ww-error" role="alert">{{ s.revisionsFailed }}</p> }
        @else if (revisions() === null) { <p role="status">{{ s.loading }}</p> }
        @else if (!revisions()!.length) { <p>{{ s.revisionsNone }}</p> }
        @else {
          <ol class="ww-cmt-rev">
            @for (x of revisions()!; track x.version) { <li><p class="ww-hint">{{ revisionLine(x) }}</p>
              @if (x.textVisible === false) { <p class="ww-muted">{{ s.revisionHidden }}</p> } @else { <p class="ww-cmt-body">{{ x.priorBody }}</p> }</li> }
          </ol>
        }
        <div class="ww-dialog-actions"><button class="ww-btn" type="button" (click)="revisionsOf.set(null)">{{ s.close }}</button></div>
      </ww-wo-dialog>
    }
  `,
})
export class CommentThread {
  readonly s = cm5;
  readonly r = rq3.comments;
  readonly c = { req: rq3.common.req, remove: cm5.removeButton };
  readonly max = COMMENT_MAX;
  readonly commentKey = CMT_THREAD_FORM;
  readonly replyKey = WRQ_OWNER_REPLY_FORM;
  readonly editKey = CMT_EDIT_FORM;
  readonly hideKey = CMT_HIDE_FORM;
  readonly unhideKey = CMT_UNHIDE_FORM;
  readonly sealedNote = SEALED_NOTE;
  readonly photoAccept = PHOTO_ACCEPT;
  readonly photoMessage = w5.files.photoMessage;
  readonly ids = `ww-cmt-${++seq}`;

  private readonly api = inject(Api);
  private readonly op = inject(OpApi);
  private readonly session = inject(Session);
  private readonly dirty = inject(DirtyTracker);
  private readonly savedFb = inject(Saved);
  private readonly host = inject(ElementRef<HTMLElement>);

  /** request or work_order (F76). */
  readonly subjectType = input.required<SubjectType>();
  readonly subjectId = input.required<string>();
  /** The comments the enclosing record already carries (R3a request view): shown until the thread is read; a new array reloads. */
  readonly initial = input<CommentView[] | null>(null);
  /** A staff composer (comments.create, decided by the enclosing screen). */
  readonly canPost = input(false);
  /** The signed-in requester's reply form (R3a, T9). */
  readonly canReply = input(false);
  /** The requester's own view: internal controls absent. */
  readonly requesterView = input(false);
  readonly safetyFlagged = input(false);
  /** The subject has a requester (a request always; a work order through its request link). */
  readonly hasRequester = input(true);
  /** A closed order (F80): the composer shows the sealed-record line; Edit is refused by the server. */
  readonly sealed = input(false);
  readonly posted = output<void>();

  readonly items = signal<CommentView[] | null>(null);
  readonly windowMinutes = signal<number | null>(null);
  /** The thread view's own flags (backend CommentThreadView); null until read or when the server does not send them. */
  readonly info = signal<ThreadInfo | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly now = signal(new Date());

  readonly body = signal('');
  readonly visibility = signal<Visibility>('internal');
  readonly bodyError = signal('');
  readonly postError = signal('');
  readonly failed = signal(false);
  readonly busy = signal(false);
  readonly draftRestored = signal(false);
  readonly confirming = signal<Confirm | null>(null);
  readonly actionError = signal('');

  readonly picked = signal<PickedMention[]>([]);
  readonly query = signal<string | null>(null);
  readonly options = signal<MentionCandidate[]>([]);
  readonly pickerDone = signal(false);
  readonly active = signal(0);
  private queryAt = -1;
  private caret = 0;
  private pickerSeq = 0;
  private pickerTimer: ReturnType<typeof setTimeout> | null = null;

  readonly staged = signal<StagedFile[]>([]);
  readonly photoRefusedNotice = signal(false);

  readonly editing = signal<string | null>(null);
  readonly editText = signal('');
  readonly editError = signal('');

  readonly reasonDlg = signal<ReasonDialog | null>(null);
  readonly reasonText = signal('');
  readonly reasonError = signal('');

  readonly revisionsOf = signal<CommentView | null>(null);
  readonly revisions = signal<CommentRevision[] | null>(null);
  readonly revisionsError = signal(false);

  /** One post attempt's client id (H2 idempotency key): kept for a retry of the same payload. */
  private attemptId: string | null = null;
  private attemptPayload = '';

  readonly administer = computed(() => this.info()?.canAdminister ?? this.session.permissions().has('comments.administer'));
  readonly safety = computed(() => this.info()?.safetyFlagged ?? this.safetyFlagged());
  readonly requesterOk = computed(() => this.info()?.hasRequester ?? this.hasRequester());
  readonly sealedNow = computed(() => this.info()?.sealed ?? this.sealed());
  private readonly auditor = computed(() => this.session.permissions().has('audit.view') && !this.session.permissions().has('comments.create'));
  readonly canCompose = computed(() => this.canPost() && this.info()?.canPost !== false && !this.requesterView());
  readonly readOnly = computed(() => !this.canCompose() && !this.canReply() && !this.requesterView() && this.loaded());
  readonly loaded = computed(() => this.items() !== null);
  readonly sorted = computed(() => [...(this.items() ?? this.initial() ?? [])].sort((a, b) => (a.postedAt ?? '').localeCompare(b.postedAt ?? '')));
  readonly heading = computed(() => fmt(this.r.title, { count: this.sorted().length }));
  readonly noMatch = computed(() => fmt(this.s.pickerNone, { q: (this.query() ?? '').trim() }));
  readonly pickerStatus = computed(() => (this.query() !== null && this.options().length ? fmt(this.s.pickerCount, { count: this.options().length }) : ''));

  private readonly path = computed(() => `${this.subjectType() === 'request' ? '/requests' : '/work-orders'}/${encodeURIComponent(this.subjectId())}/comments`);

  constructor() {
    effect(() => {
      this.subjectId();
      this.initial();
      untracked(() => void this.load());
    });
    effect(() => {
      const id = this.subjectId();
      untracked(() => this.restoreDraft(id));
    });
    const timer = setInterval(() => this.now.set(new Date()), TICK_MS);
    inject(DestroyRef).onDestroy(() => {
      clearInterval(timer);
      if (this.pickerTimer) clearTimeout(this.pickerTimer);
    });
  }

  // ---------------------------------------------------------------------------------------------- reading

  async load(): Promise<void> {
    try {
      const t = threadOf(await this.api.get<unknown>(this.path()));
      this.items.set(t.items);
      this.windowMinutes.set(t.editWindowMinutes);
      this.info.set(t);
      this.loadError.set(null);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      if (this.items() === null && this.initial()?.length) {
        this.items.set(this.initial());
        return;
      }
      this.loadError.set(x);
    }
  }

  when = (iso: string | null | undefined) => shortDateTime(iso);
  visLabel = (v: string) => visibilityLabel(v);
  hidden = (m: CommentView) => isHidden(m);
  edited = (m: CommentView) => isEdited(m);
  hiddenText = (m: CommentView) => hiddenLine(m);
  fileName = (a: CommentAttachmentView) => a.fileName || a.label || this.s.files;
  fileUrl = (a: CommentAttachmentView) => a.contentUrl || a.url || null;
  named = (template: string, f: StagedFile) => fmt(template, { name: f.file.name });

  author(m: CommentView): string {
    if (this.requesterView()) {
      if (m.authorName || m.author) return (m.authorName || m.author) as string; // the server words it: "You" or "Maintenance team"
      return m.mine || m.authorKind === 'contact' ? this.r.you : this.r.reviewer;
    }
    const name = m.authorName || m.author || '';
    return m.authorKind === 'contact' ? `${name || '-'}${this.r.requesterSuffix}` : name || '-';
  }

  private mine(m: CommentView): boolean {
    if (typeof m.mine === 'boolean') return m.mine;
    const me = this.session.me()?.user.id;
    return !!me && (m.authorId === me || m.authorUserId === me);
  }

  /** Minutes left to edit: from editableUntil when given, else from the rule window the thread carries. */
  private minutesLeft(m: CommentView): number {
    const now = this.now();
    if (m.editableUntil) {
      const left = Date.parse(m.editableUntil) - now.getTime();
      return Number.isNaN(left) || left <= 0 ? 0 : Math.ceil(left / 60_000);
    }
    const w = this.windowMinutes();
    return w === null ? 0 : editMinutesLeft(m.postedAt, now, w);
  }

  minutesLeftText(m: CommentView): string {
    const n = this.minutesLeft(m);
    return n > 0 ? fmt(this.s.minutesLeft, { minutes: n }) : '';
  }

  private editable(m: CommentView): boolean {
    const server = actionsOf(m);
    if (server) return server.has('edit');
    const w = this.windowMinutes();
    if (m.editableUntil) return this.mine(m) && !isHidden(m) && !m.afterSeal && this.minutesLeft(m) > 0;
    return w !== null && canEdit({ mine: this.mine(m), status: isHidden(m) ? 'hidden' : 'posted', afterSeal: !!m.afterSeal, postedAt: m.postedAt }, this.now(), w);
  }

  /** The per-comment actions in a fixed order: the server's list when it sends one, else derived from the permissions. */
  itemActions(m: CommentView): string[] {
    const server = actionsOf(m);
    const out: string[] = [];
    const has = (a: string, derived: boolean) => (server ? server.has(a) : derived);
    const hiddenNow = isHidden(m);
    if (!hiddenNow && this.editable(m)) out.push('edit');
    if (has('make_visible', !hiddenNow && m.visibility !== 'requester' && this.requesterOk() && this.canCompose() && (this.mine(m) || this.administer()))) out.push('make_visible');
    if (!hiddenNow && has('hide', this.administer() || (this.mine(m) && this.minutesLeft(m) > 0))) out.push('hide');
    if (hiddenNow && has('unhide', this.administer())) out.push('unhide');
    if (isEdited(m) && has('revisions', this.administer() || this.auditor())) out.push('revisions');
    return out;
  }

  // ---------------------------------------------------------------------------------------------- composer

  typed(e: Event): void {
    const t = e.target as HTMLTextAreaElement;
    this.body.set(t.value);
    this.caret = t.selectionStart ?? t.value.length;
    this.bodyError.set('');
    this.failed.set(false);
    this.updateQuery(t.value, this.caret);
  }

  /** The typeahead query at the caret, except right after a mention already chosen. */
  private updateQuery(text: string, caret: number): void {
    let q = mentionQuery(text, caret);
    const at = text.slice(0, caret).lastIndexOf('@');
    if (q !== null && this.picked().some((m) => text.startsWith(`@${m.label}`, at) && caret >= at + 1 + m.label.length)) q = null;
    if (q !== null && q.length > QUERY_MAX) q = null;
    if (q === this.query()) return;
    this.query.set(q);
    this.queryAt = at;
    this.options.set([]);
    this.pickerDone.set(false);
    this.active.set(0);
    if (this.pickerTimer) clearTimeout(this.pickerTimer);
    if (q === null) return;
    const n = ++this.pickerSeq;
    this.pickerTimer = setTimeout(() => void this.fetchCandidates(q, n), PICKER_DELAY_MS);
  }

  private async fetchCandidates(q: string, n: number): Promise<void> {
    try {
      const body = await this.api.get<unknown>('/comments/mention-candidates', { subjectType: this.subjectType(), subjectId: this.subjectId(), q: q.trim() });
      if (n !== this.pickerSeq) return;
      this.options.set(listOf<MentionCandidate>(body).filter((c) => !!c?.id && !!candidateName(c)).slice(0, PICKER_MAX));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      if (n !== this.pickerSeq) return;
      this.options.set([]);
    }
    this.pickerDone.set(true);
    this.active.set(0);
  }

  optionName(o: MentionCandidate): string {
    return o.kind === 'role' ? `${this.s.rolePrefix}${candidateName(o)}` : candidateName(o);
  }

  optionMeta(o: MentionCandidate): string {
    if (o.detail) return o.detail;
    if (o.kind === 'role' && typeof o.memberCount === 'number') return fmt(this.s.members, { count: o.memberCount });
    return [o.roleName, o.siteName].filter(Boolean).join(', ');
  }

  pickerKey(e: KeyboardEvent): void {
    const list = this.options();
    if (this.query() === null || !list.length) return;
    if (e.key === 'ArrowDown') {
      e.preventDefault();
      this.active.set((this.active() + 1) % list.length);
    } else if (e.key === 'ArrowUp') {
      e.preventDefault();
      this.active.set((this.active() - 1 + list.length) % list.length);
    } else if (e.key === 'Enter' || e.key === 'Tab') {
      e.preventDefault();
      this.pick(list[this.active()] ?? list[0]);
    } else if (e.key === 'Escape') {
      e.preventDefault();
      e.stopPropagation();
      this.closePicker();
    }
  }

  blurred(): void {
    // a click on an option keeps the focus (mousedown is prevented), so a blur means the person moved on
    setTimeout(() => {
      const box = this.textarea();
      if (box && document.activeElement !== box) this.closePicker();
    }, PICKER_DELAY_MS);
  }

  private closePicker(): void {
    if (this.pickerTimer) clearTimeout(this.pickerTimer);
    this.pickerSeq++;
    this.query.set(null);
    this.options.set([]);
    this.pickerDone.set(false);
  }

  private textarea(): HTMLTextAreaElement | null {
    return (this.host.nativeElement as HTMLElement).querySelector<HTMLTextAreaElement>(`#${this.ids}-b`);
  }

  /** Replaces "@query" with "@Name " and keeps the id (never the name) for the post. */
  pick(o: MentionCandidate): void {
    const text = this.body();
    const at = this.queryAt;
    if (at < 0) return;
    const label = candidateName(o);
    const caret = Math.max(this.caret, at + 1);
    const insert = `@${label} `;
    const next = text.slice(0, at) + insert + text.slice(caret);
    this.body.set(next);
    const kind: 'user' | 'role' = o.kind === 'role' ? 'role' : 'user';
    if (!this.picked().some((m) => m.kind === kind && m.id === o.id)) this.picked.set([...this.picked(), { kind, id: o.id, label }]);
    this.closePicker();
    const pos = at + insert.length;
    this.caret = pos;
    const box = this.textarea();
    if (box) {
      box.value = next;
      box.focus();
      box.setSelectionRange(pos, pos);
    }
  }

  pickFile(): void {
    (document.getElementById(`${this.ids}-f`) as HTMLInputElement | null)?.click();
  }

  fileState(f: StagedFile): string {
    return f.state === 'uploading' ? this.s.uploading : f.state === 'attached' ? this.s.attached : f.state === 'refused' ? this.s.refused : this.s.notAttached;
  }

  private patchFile(key: string, change: Partial<StagedFile>): void {
    this.staged.set(this.staged().map((f) => (f.key === key ? { ...f, ...change } : f)));
  }

  async chosen(e: Event): Promise<void> {
    const box = e.target as HTMLInputElement;
    const list = [...(box.files ?? [])];
    box.value = '';
    if (!list.length) return;
    const added: StagedFile[] = list.map((file) => {
      const ok = photoAllowed(file);
      return { key: uuidv7(), file, state: ok ? 'uploading' : 'refused', fileId: null, message: ok ? null : this.photoMessage };
    });
    this.photoRefusedNotice.set(added.some((f) => f.state === 'refused'));
    this.staged.set([...this.staged(), ...added]);
    for (const f of added) if (f.state === 'uploading') await this.upload(f);
  }

  /** H3: the staged upload; the file id goes in attachmentIds. The key is the client operation id (a retry stores one file). */
  async upload(f: StagedFile): Promise<void> {
    this.patchFile(f.key, { state: 'uploading', message: null });
    try {
      const res = await this.op.uploadWith<{ fileId?: string; id?: string }>('/comments/attachments', f.file, { subjectType: this.subjectType(), subjectId: this.subjectId() }, f.key);
      this.patchFile(f.key, { state: 'attached', fileId: res?.fileId ?? res?.id ?? null });
    } catch (x) {
      const status = x instanceof ApiError ? x.status : 'offline';
      const kind = failureKind(status);
      const message = kind === 'retry' ? null : x instanceof ApiError && x.status === 415 ? this.photoMessage : (x instanceof ApiError && x.problem?.detail) || this.s.refusedGeneric;
      this.patchFile(f.key, { state: kind === 'retry' ? 'not_attached' : 'refused', message });
    }
  }

  removeFile(f: StagedFile): void {
    this.staged.set(this.staged().filter((x) => x.key !== f.key));
    if (!this.staged().some((x) => x.state === 'refused')) this.photoRefusedNotice.set(false);
  }

  private check(): string | null {
    const text = this.body().trim();
    if (!text && !this.staged().some((f) => f.state === 'attached')) return this.r.bodyRequired;
    if (text.length > COMMENT_MAX) return rq3.dialog.textLong;
    return null;
  }

  post(): void {
    const err = this.check();
    this.bodyError.set(err ?? '');
    this.postError.set('');
    if (err) {
      setTimeout(() => this.textarea()?.focus());
      return;
    }
    if (this.staged().some((f) => f.state === 'uploading')) {
      this.postError.set(this.s.waitUpload);
      return;
    }
    const steps = confirmSteps(this.visibility(), this.safety());
    if (steps > 0) {
      this.confirming.set({ step: 1, target: 'post' });
      return;
    }
    void this.send(false);
  }

  keepInternal(): void {
    if (this.confirming()?.target === 'post') this.visibility.set('internal');
    this.confirming.set(null);
  }

  confirmed(): void {
    const cf = this.confirming();
    if (!cf) return;
    if (cf.step === 1 && this.safety()) {
      this.confirming.set({ ...cf, step: 2 });
      return;
    }
    this.confirming.set(null);
    const safety = cf.step === 2;
    if (cf.target === 'post') void this.send(safety);
    else void this.makeVisible(cf.target, safety);
  }

  private payload(confirmedSafety: boolean) {
    const text = this.body();
    const id = this.attemptIdFor(text, confirmedSafety);
    return commentBody({
      id, text, visibility: this.visibility(), mentions: mentionsInText(text, this.picked()),
      attachmentIds: this.staged().filter((f) => f.state === 'attached' && f.fileId).map((f) => f.fileId as string), confirmedSafety,
    });
  }

  /** The same id while the payload is the same (a retry), a new one when anything changed. */
  private attemptIdFor(text: string, confirmedSafety: boolean): string {
    const sig = JSON.stringify([text.trim(), this.visibility(), this.picked().map((m) => m.id), this.staged().map((f) => f.fileId), confirmedSafety]);
    if (!this.attemptId || sig !== this.attemptPayload) {
      this.attemptId = uuidv7();
      this.attemptPayload = sig;
    }
    return this.attemptId;
  }

  private lastSafety = false;

  retryPost(): void {
    void this.send(this.lastSafety);
  }

  async send(confirmedSafety: boolean): Promise<void> {
    if (this.busy()) return;
    this.lastSafety = confirmedSafety;
    this.busy.set(true);
    this.postError.set('');
    const visible = this.visibility() === 'requester';
    try {
      await this.api.post(this.path(), this.payload(confirmedSafety));
      this.resetComposer();
      this.dirty.clear(this.commentKey);
      this.savedFb.saved(visible ? this.r.postedVisible : this.r.posted);
      await this.load();
      this.posted.emit();
    } catch (x) {
      this.postFailed(x, this.ids + '-b');
    } finally {
      this.busy.set(false);
    }
  }

  private postFailed(x: unknown, field: string): void {
    const status = x instanceof ApiError ? x.status : 'offline';
    const kind = failureKind(status);
    if (kind === 'retry') {
      this.failed.set(true);
      this.keepDraft();
      return;
    }
    this.failed.set(false);
    if (kind === 'rate_limited') {
      this.postError.set(fmt(this.s.rateLimited, { seconds: (x as ApiError).retryAfterSeconds }));
    } else if (problemCode(x) === 'mention_not_allowed') {
      this.postError.set((x as ApiError).problem?.detail || MENTION_REFUSED);
    } else {
      const fe = x instanceof ApiError ? Object.values(x.fieldErrors())[0] : undefined;
      if (fe) {
        this.bodyError.set(fe);
        setTimeout(() => document.getElementById(field)?.focus());
        return;
      }
      this.postError.set((x instanceof ApiError && x.problem?.detail) || (status === 403 ? this.s.denied : this.r.notPostedBody));
    }
    setTimeout(() => document.getElementById(this.ids + '-err')?.focus());
  }

  private resetComposer(): void {
    this.body.set('');
    this.visibility.set('internal');
    this.picked.set([]);
    this.staged.set([]);
    this.photoRefusedNotice.set(false);
    this.bodyError.set('');
    this.postError.set('');
    this.failed.set(false);
    this.draftRestored.set(false);
    this.attemptId = null;
    this.attemptPayload = '';
    this.closePicker();
    this.dropDraft();
  }

  /** Cancel clears the form (and its kept draft). */
  cancel(): void {
    this.resetComposer();
    this.dirty.clear(this.commentKey);
  }

  /** The signed-in requester's reply (R3a T9): always requester-visible, no mentions, no photos. */
  async reply(): Promise<void> {
    const err = this.check();
    this.bodyError.set(err ?? '');
    if (err) {
      setTimeout(() => document.getElementById(this.ids + '-r')?.focus());
      return;
    }
    if (this.busy()) return;
    this.busy.set(true);
    this.postError.set('');
    try {
      await this.api.post(this.path(), { id: this.attemptIdFor(this.body(), false), body: this.body().trim(), visibility: 'requester' });
      this.resetComposer();
      this.dirty.clear(this.replyKey);
      this.savedFb.saved(this.r.replied);
      await this.load();
      this.posted.emit();
    } catch (x) {
      this.postFailed(x, this.ids + '-r');
    } finally {
      this.busy.set(false);
    }
  }

  // ---------------------------------------------------------------------------------------------- kept draft (WOM-57-AC2)

  /** sessionStorage, tab only, keyed by organization, person and subject (the idle-timeout drafts' prefix, so sign-out purges it). */
  private draftKey(id = this.subjectId()): string | null {
    const me = this.session.me();
    return me ? `ww.draft.v1.${me.organization.id}.${me.user.id}./comments/${this.subjectType()}/${id}` : null;
  }

  private keepDraft(): void {
    const key = this.draftKey();
    if (!key || !this.body().trim()) return;
    try {
      const fields = { text: this.body(), visibility: this.visibility() };
      sessionStorage.setItem(key, JSON.stringify({ savedAt: new Date().toISOString(), url: key, forms: { [this.commentKey]: { context: this.subjectId(), fields } } }));
    } catch {
      // storage blocked or full: the text stays in the composer, as without a draft store
    }
  }

  private restoreDraft(id: string): void {
    const key = this.draftKey(id);
    if (!key) return;
    try {
      const raw = sessionStorage.getItem(key);
      if (!raw) return;
      sessionStorage.removeItem(key);
      const d = JSON.parse(raw) as { savedAt?: string; forms?: Record<string, { fields?: { text?: string; visibility?: string } }> };
      const saved = Date.parse(d.savedAt ?? '');
      const f = d.forms?.[this.commentKey]?.fields;
      if (Number.isNaN(saved) || Date.now() - saved > DRAFT_TTL_MS || !f?.text) return;
      this.body.set(f.text);
      this.visibility.set(f.visibility === 'requester' ? 'requester' : 'internal');
      this.draftRestored.set(true);
    } catch {
      // unreadable: nothing restored
    }
  }

  private dropDraft(): void {
    const key = this.draftKey();
    try {
      if (key) sessionStorage.removeItem(key);
    } catch {
      // storage blocked
    }
  }

  // ---------------------------------------------------------------------------------------------- per comment

  startEdit(m: CommentView): void {
    this.editing.set(m.id);
    this.editText.set(m.body ?? '');
    this.editError.set('');
    setTimeout(() => document.getElementById(this.ids + '-ed')?.focus());
  }

  cancelEdit(): void {
    this.editing.set(null);
    this.editText.set('');
    this.editError.set('');
    this.dirty.clear(this.editKey);
  }

  /** H4: PUT /comments/{id} {body, rowVersion}; the prior text is kept by the server. */
  async saveEdit(m: CommentView): Promise<void> {
    const text = this.editText().trim();
    if (!text) {
      this.editError.set(this.r.bodyRequired);
      return;
    }
    if (text.length > COMMENT_MAX) {
      this.editError.set(rq3.dialog.textLong);
      return;
    }
    if (this.busy()) return;
    this.busy.set(true);
    try {
      await this.api.put(`/comments/${encodeURIComponent(m.id)}`, { body: text, rowVersion: m.rowVersion ?? null });
      this.editing.set(null);
      this.dirty.clear(this.editKey);
      this.savedFb.saved(this.s.updated);
      await this.load();
    } catch (x) {
      if (!(x instanceof ApiError) || failureKind(x.status) === 'retry') this.editError.set(this.s.notSent);
      else this.editError.set(Object.values(x.fieldErrors())[0] || x.problem?.detail || (x.status === 403 ? this.s.denied : this.s.refusedGeneric));
    } finally {
      this.busy.set(false);
    }
  }

  askVisible(m: CommentView): void {
    this.actionError.set('');
    this.confirming.set({ step: 1, target: m });
  }

  /** H5: one way, internal to requester; a safety-flagged subject sends confirmSafety after the second confirm. */
  private async makeVisible(m: CommentView, confirmSafety: boolean): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    try {
      await this.api.post(`/comments/${encodeURIComponent(m.id)}/visibility`, { visibility: 'requester', confirmSafety, rowVersion: m.rowVersion ?? null });
      this.savedFb.saved(this.s.madeVisible);
      await this.load();
    } catch (x) {
      this.actionError.set(this.refusal(x));
    } finally {
      this.busy.set(false);
    }
  }

  openReason(kind: 'hide' | 'unhide', m: CommentView): void {
    this.actionError.set('');
    this.reasonText.set('');
    this.reasonError.set('');
    this.reasonDlg.set({ kind, comment: m });
  }

  closeReason(): void {
    const d = this.reasonDlg();
    this.reasonDlg.set(null);
    this.reasonText.set('');
    this.reasonError.set('');
    if (d) this.dirty.clear(d.kind === 'hide' ? this.hideKey : this.unhideKey);
  }

  /** H6: POST /comments/{id}/hide or /unhide {reason, rowVersion}. */
  async saveReason(d: ReasonDialog): Promise<void> {
    const reason = this.reasonText().trim();
    if (!reason) {
      this.reasonError.set(this.s.reasonRequired);
      setTimeout(() => document.getElementById(this.ids + '-rs')?.focus());
      return;
    }
    if (this.busy()) return;
    this.busy.set(true);
    try {
      await this.api.post(`/comments/${encodeURIComponent(d.comment.id)}/${d.kind}`, { reason, rowVersion: d.comment.rowVersion ?? null });
      this.closeReason();
      this.savedFb.saved(d.kind === 'hide' ? this.s.hidden : this.s.unhidden);
      await this.load();
    } catch (x) {
      const fe = x instanceof ApiError ? x.fieldErrors()['reason'] ?? x.fieldErrors()['Reason'] : undefined;
      this.reasonError.set(fe || this.refusal(x));
    } finally {
      this.busy.set(false);
    }
  }

  /** H7: the earlier versions (administrators and auditors). */
  async openRevisions(m: CommentView): Promise<void> {
    this.revisionsOf.set(m);
    this.revisions.set(null);
    this.revisionsError.set(false);
    try {
      const list = listOf<CommentRevision>(await this.api.get<unknown>(`/comments/${encodeURIComponent(m.id)}/revisions`));
      this.revisions.set([...list].sort((a, b) => (a.version ?? 0) - (b.version ?? 0)));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.revisionsError.set(true);
    }
  }

  revisionLine(x: CommentRevision): string {
    return fmt(this.s.revisionLine, { version: x.version, time: shortDateTime(x.editedAt), name: x.editedByName || x.editedBy || '-' });
  }

  private refusal(x: unknown): string {
    if (!(x instanceof ApiError) || failureKind(x.status) === 'retry') return this.s.notSent;
    if (x.status === 429) return fmt(this.s.rateLimited, { seconds: x.retryAfterSeconds });
    return x.problem?.detail || (x.status === 403 ? this.s.denied : this.s.refusedGeneric);
  }
}
