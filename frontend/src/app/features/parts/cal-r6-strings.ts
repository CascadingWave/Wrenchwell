/**
 * Run 15 R6 (FDA-24 to FDA-28; spec Pack D R6 4.7 to 4.10): strings of the calibration profile fields, the tolerance modes, the computed limits,
 * the out-of-tolerance outcome, the return-to-service refusal on every return screen and the PM link to a calibration record. English only (P3);
 * whole sentences with named placeholders, filled with fmt(). Lazy: imported only by lazily loaded screens. The calibration profile is generic
 * (no pack is named here). Wording rule: the product records, calculates and reminds; it never states that a calibration was adequate.
 */
export const cal6 = {
  record: {
    profileFields: 'What the calibration profile asks for',
    occurredAtShort: 'Work done at', procedureShort: 'Method', standardShort: 'Reference standard', environmentShort: 'Environment',
    correctionShort: 'Correction reason', pmCycleYes: 'Yes: approving this record completed the open PM cycle',
    correctsHint: 'This new record corrects an earlier one; both stay visible.',
    profileLine: 'Calibration profile {code}, version {version}: the fields below are what this profile asks for at approval.',
    kind: 'Record kind', kinds: { calibration: 'Calibration', accuracy_check: 'Accuracy check' } as Record<string, string>,
    occurredAt: 'When the work was done (site time, {zone})', occurredHint: 'The calibration date is the site date of this time.',
    occurredRequired: 'Enter when the work was done.',
    lateReason: 'Why it is entered late (3 to 500 characters)', lateHint: 'Asked when the record is saved well after the work was done.',
    // Run 16 R5 (FX16-44): the method document revision (an approved revision of a document you can see)
    methodDocument: 'Method document (search by title)', methodDocumentHint: 'Type part of the title, then press Enter or leave the field. Only approved revisions can be chosen.',
    methodDocumentChoose: 'Choose the document', methodRevision: 'Method document revision', methodRevisionChoose: 'Choose the approved revision',
    methodRevisionLine: '{title}, revision {n}', methodRevisionNone: 'This document has no approved revision.', methodDocumentNone: 'No document found.',
    methodChosen: 'Chosen: {line}', methodHidden: 'a document revision you cannot see (it stays stored until you clear it)', methodClear: 'Clear the method document', methodShort: 'Method document',
    procedure: 'Method (procedure reference, up to 300 characters)', procedureHint: 'The written method used, for example its document number and revision.',
    standardAsset: 'Reference standard (a measuring instrument)', chooseStandard: 'Choose the reference standard', standardCertExpiry: 'Reference standard certificate expiry',
    standardUsedHint: 'Leave blank to use the tag and name of the reference standard chosen above.',
    environment: 'Environment (for example temperature and humidity, up to 300 characters)',
    adjustment: 'Was the instrument adjusted?', adjustedYes: 'Yes, adjusted', adjustedNo: 'No, not adjusted', adjustmentRequired: 'Answer whether the instrument was adjusted.',
    correctionReason: 'Why this record corrects the earlier one (3 to 500 characters)', correctionRequired: 'Give the reason in 3 to 500 characters.',
    corrects: 'This record corrects {number}.', correctsOpen: 'Open the record it corrects', correct: 'Record a correction',
    correctedBy: 'Corrected by', correctedByOne: 'Open the correcting record {n}',
    sourceWorkOrder: 'Calibration job', openJob: 'Open the work order', pmCycle: 'Completed the PM cycle', profile: 'Profile applied',
    lateEntry: 'Entered late', lateYes: 'Yes: {reason}', recordedAt: 'Recorded at',
    toleranceMode: 'Tolerance mode', chooseMode: 'Choose the tolerance mode',
    modes: { absolute: 'Absolute (in the unit of the point)', percent_of_reading: 'Percent of reading', percent_of_span: 'Percent of span' } as Record<string, string>,
    modeShort: { absolute: 'absolute', percent_of_reading: '% of reading', percent_of_span: '% of span' } as Record<string, string>,
    toleranceValue: 'Tolerance', span: 'Span of the instrument', modeRequired: 'Choose the tolerance mode.', valueBad: 'Enter the tolerance as a number of 0 or more.',
    percentBad: 'A percentage tolerance is 0 to 100 with at most 4 decimals.', spanBad: 'Enter the span (greater than 0) for a percent-of-span tolerance.',
    toleranceLine: '{value} {mode}', toleranceSpan: '{value} {mode} of span {span}',
    foundLimit: 'Limit for the as-found reading', leftLimit: 'Limit for the as-left reading', formula: 'Formula in force',
    foundFormula: 'As found: {text}', leftFormula: 'As left: {text}', computedBy: 'Worked out by the server with the registered tolerance comparison; shown as stored.',
    rounding: 'Comparison rounding: {rule}, scale {scale} (set {code}, {status}).',
    // the outcome of an approval (FDA-28)
    ootTitle: 'Found outside the recorded tolerance',
    ootSet: 'At least one as-found reading was outside the recorded tolerance. The instrument was set out of service and the people named for this notice were told.',
    ootAlready: 'At least one as-found reading was outside the recorded tolerance. The instrument was already out of service, so no second status change was made.',
    ootLink: 'See the out-of-service status change in the asset timeline', withinTitle: 'Every as-found reading was within the recorded tolerance.',
    // the refusals (readable text of the server's codes)
    missingTitle: 'Before approval, the calibration profile asks for:',
    missing: {
      occurred_at_required: 'when the work was done', procedure_required: 'the method (procedure reference)', standard_required: 'the reference standard',
      adjustment_choice_required: 'whether the instrument was adjusted', as_left_required: 'the as-left reading of every point',
      environment_required: 'the environment', late_reason_required: 'the reason it is entered late',
    } as Record<string, string>,
    codes: {
      tolerance_mode_required: 'At this site each point names how its tolerance is given (absolute, percent of reading or percent of span); the plus and minus fields are not used here.',
      tolerance_input_invalid: 'Enter each tolerance as a number with at most 6 decimals.',
      occurred_at_in_future: 'The time the work was done cannot be in the future.',
      performed_on_mismatch: 'The calibration date is the site date of the time the work was done.',
      late_reason_required: 'This record is saved well after the work was done. Say why it is entered late.',
      correction_reason_required: 'Say why this record corrects the earlier one.',
      adjustment_mismatch: 'The adjustment answer does not match the readings: an as-left reading that differs from its as-found means the instrument was adjusted.',
      standard_not_an_instrument: 'Choose a measuring instrument of this organization as the reference standard.',
      record_kind_not_in_profile: 'Choose a record kind of the calibration profile.',
      pm_cycle_not_for_instrument: 'The calibration job belongs to a PM of another instrument or record kind.',
    } as Record<string, string>,
  },
  ret: {
    refused: 'This instrument returns to service only after a calibration record with result pass or adjusted is approved.',
    record: 'Record a calibration',
  },
  pm: {
    completes: 'Completes from an approved calibration record', none: 'No (completes as usual)',
    kinds: { calibration: 'Calibration record', accuracy_check: 'Accuracy check record' } as Record<string, string>,
    hint: 'For maintenance or periodic inspection PMs on measuring instruments: the approved record of this kind completes the open cycle.',
    requiresInstrument: 'Every target of a PM that completes from a calibration record must be a measuring instrument ({count} target asset(s) are not).',
    requiresInstrumentNoCount: 'Every target of a PM that completes from a calibration record must be a measuring instrument.',
    view: 'Completes from', viewNone: 'Not from a calibration record',
  },
};
