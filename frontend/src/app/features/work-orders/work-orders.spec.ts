import { CLIENT_OPERATION_HEADER, CreateAttempt, isUuidV7, uuidv7 } from './client-id';
import { WOM_ADD_FORM, WOM_EDIT_FORM, WOM_FORM_KEYS, WOM_REASON_FORM, WOM_STATUS_FORM, WOM_TRANSITION_FORM, WOM_TYPE_FORM } from './form-keys';
import { OTHER_REASON_CODE, REASON_TEXT_MAX, reasonErrors, transitionButtons, workOrderTracker } from './models';
import { validateWorkOrder } from './wo-add';

/**
 * Run 3 R1a work order screens, pure parts (R1a contract section 5): the stable form keys, the client UUIDv7 of a create
 * attempt (spec 2.5), the transition buttons drawn only from the server's allowedTransitions (WOM-04: an illegal status
 * is never offered), and the reason rule (hold, cancel, decline need a reason; "other" needs a text, at most 200).
 */
describe('work order form keys (UX1 OF1)', () => {
  it('WOMFORMS_GivenTheFormKeyConstants_WhenListed_ThenEveryKeyIsUniqueAndNamedWom', () => {
    expect(new Set(WOM_FORM_KEYS).size).toBe(WOM_FORM_KEYS.length);
    for (const k of WOM_FORM_KEYS) expect(k).toMatch(/^wom-[a-z-]+$/);
  });

  it('WOMFORMS_GivenTheContractNames_WhenRead_ThenTheyMatchTheMockups', () => {
    expect([WOM_ADD_FORM, WOM_EDIT_FORM, WOM_TRANSITION_FORM, WOM_TYPE_FORM, WOM_STATUS_FORM, WOM_REASON_FORM])
      .toEqual(['wom-add', 'wom-edit', 'wom-transition', 'wom-type', 'wom-status', 'wom-reason']);
    for (const k of ['wom-add', 'wom-edit', 'wom-transition', 'wom-type', 'wom-status', 'wom-reason']) expect(WOM_FORM_KEYS).toContain(k);
  });
});

describe('client id (spec 2.5, MOB-08 create id)', () => {
  it('WOMCLIENTID_GivenUuidv7_WhenMade_ThenItHasTheVersion7ShapeAndVariant', () => {
    for (let i = 0; i < 50; i++) {
      const id = uuidv7();
      expect(id).toMatch(/^[0-9a-f]{8}-[0-9a-f]{4}-7[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/);
      expect(isUuidV7(id)).toBe(true);
    }
  });

  it('WOMCLIENTID_GivenAKnownTime_WhenMade_ThenTheFirst48BitsAreTheMilliseconds', () => {
    const now = Date.UTC(2026, 10, 2, 9, 5, 0);
    const id = uuidv7(now, (b) => b.fill(0xff));
    const ms = parseInt(id.replace(/-/g, '').slice(0, 12), 16);
    expect(ms).toBe(now);
    expect(id[14]).toBe('7');
    expect(['8', '9', 'a', 'b']).toContain(id[19]);
  });

  it('WOMCLIENTID_GivenTwoIds_WhenMadeInTheSameMillisecond_ThenTheyDiffer', () => {
    const now = Date.now();
    expect(uuidv7(now)).not.toBe(uuidv7(now));
  });

  it('WOMCLIENTID_GivenOneAttempt_WhenRetried_ThenTheSameIdIsSentUntilReset', () => {
    const a = new CreateAttempt();
    const first = a.current();
    expect(isUuidV7(first)).toBe(true);
    expect(a.current()).toBe(first); // a retry of the same attempt reuses the id
    expect(a.headers()).toEqual({ [CLIENT_OPERATION_HEADER]: first });
    expect(CLIENT_OPERATION_HEADER).toBe('X-Client-Operation-Id');
    a.reset(); // the entries changed or the attempt ended
    expect(a.current()).not.toBe(first);
  });
});

describe('transition buttons (WOM-04: only what the server allows)', () => {
  it('WOMBUTTONS_GivenAllowedTransitions_WhenDrawn_ThenOnlyThoseCodesAppearInTheFixedOrder', () => {
    const b = transitionButtons(['cancel', 'hold', 'start', 'unschedule']);
    expect(b.map((x) => x.code)).toEqual(['unschedule', 'start', 'hold', 'cancel']);
    expect(b.map((x) => x.label)).toEqual(['Unschedule', 'Start work', 'Put on hold', 'Cancel work order']);
  });

  it('WOMBUTTONS_GivenADraftWithApproveAndCancel_WhenDrawn_ThenNoStartOrCompleteIsOffered', () => {
    const codes = transitionButtons(['approve', 'cancel']).map((x) => x.code);
    expect(codes).toEqual(['approve', 'cancel']);
    expect(codes).not.toContain('start');
    expect(codes).not.toContain('complete');
  });

  it('WOMBUTTONS_GivenNothingAllowedOrUnknownCodes_WhenDrawn_ThenNoButtons', () => {
    expect(transitionButtons([])).toEqual([]);
    expect(transitionButtons(null)).toEqual([]);
    expect(transitionButtons(undefined)).toEqual([]);
    expect(transitionButtons(['fly', 'import', 'create'])).toEqual([]);
  });

  it('WOMBUTTONS_GivenReasonAndScheduleSteps_WhenDrawn_ThenTheyAskInADialogAndCancelIsDanger', () => {
    const byCode = Object.fromEntries(transitionButtons(['hold', 'cancel', 'decline', 'schedule', 'release', 'complete']).map((x) => [x.code, x]));
    expect(byCode['hold'].dialog).toBe('reason');
    expect(byCode['cancel'].dialog).toBe('reason');
    expect(byCode['decline'].dialog).toBe('reason');
    expect(byCode['schedule'].dialog).toBe('schedule');
    expect(byCode['release'].dialog).toBe('none');
    expect(byCode['release'].label).toBe('Release hold');
    // R6a F99/F103 (disclosed edit; was 'none'): the detail's Complete no longer posts the transition - it routes to the closeout
    // screen (/work-orders/:id/closeout), where the level's required data, the finding and the signature are taken. QA assumption: the
    // TransitionButton dialog union gains 'closeout' for that navigation.
    expect(byCode['complete'].dialog).toBe('closeout');
    expect(byCode['cancel'].danger).toBe(true);
    expect(byCode['hold'].danger).toBe(false);
  });

  it('WOMBUTTONS_GivenAnyAllowedList_WhenDrawn_ThenWordsAreCancelledAndDeclinedNeverRejected', () => {
    const all = transitionButtons(['submit', 'approve', 'decline', 'plan', 'schedule', 'unschedule', 'start', 'hold', 'release', 'complete', 'cancel']);
    expect(all.length).toBe(11);
    for (const b of all) {
      expect(b.label).not.toMatch(/reject|canceled|compliant/i);
    }
  });
});

describe('reason rule (hold, cancel, decline)', () => {
  it('WOMREASON_GivenNoReason_WhenChecked_ThenAReasonIsRequired', () => {
    expect(reasonErrors('', '')).toEqual({ reason: 'Choose a reason.' });
    expect(reasonErrors(null, 'text')['reason']).toBe('Choose a reason.');
  });

  it('WOMREASON_GivenOtherWithoutText_WhenChecked_ThenTheTextIsRequired', () => {
    expect(OTHER_REASON_CODE).toBe('other');
    expect(reasonErrors('other', '')).toEqual({ text: 'Describe the reason.' });
    expect(reasonErrors('other', '   ')).toEqual({ text: 'Describe the reason.' });
  });

  it('WOMREASON_GivenOtherWithText_WhenChecked_ThenNoError', () => {
    expect(reasonErrors('other', 'Contractor on strike')).toEqual({});
  });

  it('WOMREASON_GivenAListReasonWithoutText_WhenChecked_ThenNoTextIsNeeded', () => {
    expect(reasonErrors('parts', '')).toEqual({});
  });

  it('WOMREASON_GivenTextOver200_WhenChecked_ThenTooLong', () => {
    expect(REASON_TEXT_MAX).toBe(200);
    expect(reasonErrors('other', 'x'.repeat(200))).toEqual({});
    expect(reasonErrors('other', 'x'.repeat(201))['text']).toBe('Use 200 characters or fewer.');
    expect(reasonErrors('parts', 'x'.repeat(201))['text']).toBe('Use 200 characters or fewer.');
  });
});

describe('add form client checks (WOM-02 AC3)', () => {
  const blank = { title: '', description: '', typeId: 't', priorityId: 'p', locationId: 'l', dueDate: '' };

  it('WOMADD_GivenNoTitle_WhenChecked_ThenEnterATitle', () => {
    expect(validateWorkOrder(blank)).toEqual({ title: 'Enter a title.' });
  });

  it('WOMADD_GivenAllRequired_WhenChecked_ThenNoErrors', () => {
    expect(validateWorkOrder({ ...blank, title: 'Replace seal' })).toEqual({});
    expect(Object.keys(validateWorkOrder({ title: '', description: '', typeId: '', priorityId: '', locationId: '', dueDate: '' })).sort())
      .toEqual(['location', 'priority', 'title', 'type']);
  });
});

describe('status tracker of a work order (UI Standard 10.8)', () => {
  it('WOMTRACKER_GivenOnHoldFromScheduled_WhenDrawn_ThenTheScheduledStepSaysOnHold', () => {
    const t = workOrderTracker('on_hold', 'scheduled');
    expect(t.map((s) => s.label)).toEqual(['Draft', 'Approved', 'Scheduled', 'In progress', 'Completed', 'Closed']);
    expect(t[2].state).toBe('suspended');
    expect(t[2].stateWord).toBe('On hold');
    expect(t[0].state).toBe('done');
  });

  it('WOMTRACKER_GivenDeclinedOrCancelled_WhenDrawn_ThenTheWordsAreDeclinedAndCancelled', () => {
    const declined = workOrderTracker('declined', null);
    expect(declined[1].stateWord).toBe('Declined');
    expect(declined.slice(2).every((s) => s.state === 'skipped')).toBe(true);
    const cancelled = workOrderTracker('cancelled', null, 'in_progress');
    expect(cancelled[3].state).toBe('cancelled');
    expect(cancelled[3].stateWord).toBe('Cancelled');
  });
});
