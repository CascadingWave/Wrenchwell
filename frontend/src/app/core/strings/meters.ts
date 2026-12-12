/**
 * User-facing strings for round R5 meters (AST-22, PLT-34): the Meters section of the asset record, the meter
 * history screen with its entry form, and the meter dialogs (Standards Guide C4). English only by decision P3; whole
 * sentences with named placeholders ({name}), filled with fmt() from core/i18n.
 */
export const mtr = {
  section: {
    title: 'Meters', caption: 'Meters', meter: 'Meter', unit: 'Unit', source: 'Source', epoch: 'Epoch', current: 'Current reading', flag: 'Flag',
    epochN: 'Epoch {n}', noReading: 'No readings yet', needsReason: 'Needs reason', needsReasonCount: '{count} need a reason', retired: 'Retired',
    decreaseValue: '{value} (decrease)', none: 'No meters on this asset yet.', noneBody: 'Add a meter to record running hours, distance, cycles or another unit.',
    forActions: 'Meter for the actions below', add: 'Add meter', enter: 'Enter reading', replace: 'Replace meter', correct: 'Correct reading', reason: 'Give reason for decrease',
    hint: 'Unit is fixed once readings exist. A lower cumulative reading is not current until a reason is given.',
    history: 'History of {name}', loading: 'Loading meters...', what: 'meters', denied: 'Meters are not available to your role.',
    noun: 'meters', lifetime: 'total life {value}', added: 'Meter added.', replaced: 'Meter replaced. A new epoch started; total life continues.', reasonSaved: 'Reason saved. The reading now counts.',
  },
  kinds: { cumulative: 'Cumulative (only counts up)', gauge: 'Gauge (goes up and down)' } as Record<string, string>,
  kindShort: { cumulative: 'Cumulative', gauge: 'Gauge' } as Record<string, string>,
  sources: { manual: 'Manual', api: 'API', csv: 'CSV', scan: 'Scan' } as Record<string, string>,
  flags: { decrease: 'Decrease, needs reason', conflict: 'Does not fit, needs reason', outlier: 'Unusually large rise, needs reason', future_time: 'Observed ahead of the server clock' } as Record<string, string>,
  reasons: { rollover: 'Rollover (the register wrapped to zero)', replaced: 'Meter replaced (a new register started)', correction: 'Correction (the value was wrong)' } as Record<string, string>,

  dlg: {
    addTitle: 'Add meter', addIntro: 'A meter records readings in one unit. The unit cannot change once readings exist; a different unit is a new meter.', addConfirm: 'Add meter',
    name: 'Name', nameHint: 'For example Running hours or Odometer. Unique on this asset.', kind: 'Kind', unit: 'Unit', chooseUnit: 'Choose a unit', source: 'Source',
    sourceHint: 'Where readings usually come from. Readings from any channel are accepted.', rollover: 'Rollover value',
    rolloverHint: 'For a cumulative register: the value at which it wraps to zero (for example 1000000 for a six-digit odometer). Leave empty when unknown.',
    enterTitle: 'Enter reading for {name}', enterIntro: 'Record what the meter shows. Times are in the site time zone ({zone}).', enterConfirm: 'Save reading',
    value: 'Reading ({unit})', observedAt: 'Observed at ({zone})', observedHint: 'When the meter showed this value. Future times are refused.', note: 'Note',
    replaceTitle: 'Replace {name}', replaceIntro: 'The current register ends and a new one starts. Total life continues from the last counted reading.', replaceConfirm: 'Replace meter',
    replacedAt: 'Replaced at ({zone})', initial: 'First reading of the new meter ({unit})', reasonText: 'Reason',
    reasonTitle: 'Give reason for the decrease on {name}', reasonIntro: 'The reading of {value} is lower than the one before it. Choose why; the reading is kept and a counted copy is written.',
    reasonConfirm: 'Save reason', reason: 'Reason', corrected: 'Corrected value ({unit})', correctedHint: 'Only for a correction.',
    correctTitle: 'Correct reading of {value}', correctIntro: 'A correction is written as a new reading that replaces this one in totals. The original stays in the history with its audit trail.',
    correctConfirm: 'Save correction', correctNote: 'Reason for the correction',
    retireTitle: 'Retire {name}', retireIntro: 'A retired meter keeps all its readings and takes no new ones. This cannot be undone; add a new meter if needed.', retireConfirm: 'Retire meter',
    retireReason: 'Reason for retiring',
    required: 'This field is required.', number: 'Enter a number.', notNegative: 'A cumulative reading cannot be negative.', positive: 'Enter a value greater than zero.',
    future: 'The observed time cannot be in the future.', time: 'Enter a date and time.', tooLong: 'Use {max} characters or fewer.',
    belowRollover: 'The reading must be below the rollover value of {value}.',
  },

  history: {
    crumb: 'Meter history', title: '{name} history', intro: 'Every reading as recorded, with daily totals. Flagged and replaced readings stay visible and are not counted.',
    summary: 'Summary', kind: 'Kind', unit: 'Unit', source: 'Source', rollover: 'Rollover value', status: 'Status', epochs: 'Epochs', current: 'Current reading', lifetime: 'Total life',
    noCurrent: 'No counted reading yet', epochRow: 'Epoch {n}: {reason}, from {from}{to}', epochTo: ' to {to}', epochReasons: { initial: 'first register', replacement: 'replacement', rollover: 'rollover' } as Record<string, string>,
    entryTitle: 'Enter a reading', saved: 'Reading saved.', savedFlagged: 'Reading saved and flagged: {flag}. It needs a reason before it counts.', savedRollover: 'Reading saved. The meter rolled over; a new epoch started.',
    duplicate: 'This reading was already recorded; nothing new was saved.', readOnly: 'You can view this meter; recording readings is not part of your role.',
    retiredNote: 'This meter is retired. Its history is kept; it takes no new readings.',
    dailyTitle: 'Daily totals', dailyCaption: 'Daily totals of counted readings', day: 'Day ({zone})', readings: 'Readings', min: 'Lowest', max: 'Highest', avg: 'Average',
    last: 'Last', usage: 'Used in the day', life: 'Total life at end of day', noDaily: 'No counted readings in this range.',
    readingsTitle: 'Readings', readingsCaption: 'Readings, newest first', observed: 'Observed ({zone})', value: 'Value', change: 'Change', received: 'Received',
    epoch: 'Epoch', state: 'State', by: 'Recorded by', actions: 'Actions', counted: 'Counted', superseded: 'Replaced by a later entry', needsReason: 'Needs reason',
    correct: 'Correct', reason: 'Give reason', correctNamed: 'Correct the reading of {value} observed {time}', reasonNamed: 'Give a reason for the reading of {value} observed {time}',
    supersedes: 'Replaces an earlier entry: {reason}', noReadings: 'No readings yet.', noReadingsBody: 'Enter the first reading above, or import readings from CSV.',
    filterLabel: 'Filter readings by date', from: 'From', to: 'To', dateOrder: 'The end date is before the start date.', total: '{total} readings',
    days: '{total} days', retire: 'Retire meter', loading: 'Loading the meter...', what: 'meter', whatData: 'Meter',
    noun: 'readings', dailyNoun: 'days', noResults: 'No readings match these filters', noResultsBody: 'Try a wider date range.',
    savedToast: 'Reading {value} {unit} saved.',
  },
};
