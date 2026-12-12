/**
 * Run 13 R4 (FLT-50 to FLT-52; spec R4 section 6): user-facing strings of the fleet board, the files in retention and the vehicle file
 * packet action. English only (P3); whole sentences with named placeholders ({name}), filled with fmt(). Imported only by lazy chunks.
 * Wording rule: facts only. The board says "valid through", "past valid-through" and "no report"; nothing says a vehicle meets a rule.
 */
export const flt4 = {
  nav: { board: 'Fleet board', files: 'Files in retention' },
  board: {
    title: 'Fleet board',
    intro: 'One row per vehicle at your sites, read live from the records: valid-through dates, holds, open orders, roadside steps and late entries.',
    caption: 'Fleet board', what: 'the fleet board', empty: 'No vehicles at your sites', emptyBody: 'A vehicle of the Fleet class appears here once it is added at a site where Fleet is on.',
    notSetUp: 'Not set up', vehicle: 'Vehicle', site: 'Maintained at', export: 'Export CSV', count: '{n} vehicles',
    footer: 'These are facts read from the records. They are not a statement that any requirement is met.',
  },
  files: {
    title: 'Files in retention',
    intro: 'The records of disposed vehicles that are still kept: per record type the count, the earliest review date and the files on legal hold. Nothing is removed from here.',
    caption: 'Files in retention', what: 'the files in retention', empty: 'No disposed vehicle has files in retention',
    emptyBody: 'A disposed vehicle is listed here while its records are kept.', vehicle: 'Vehicle', type: 'Records', count: 'Count', review: 'Earliest review date',
    hold: 'On legal hold', state: 'State', disposed: 'Disposed on',
  },
  packet: {
    action: 'Vehicle file packet', requesting: 'Requesting...', requested: 'The vehicle file packet is being prepared. Open Audit packets to download it when it is ready.',
    open: 'Open Audit packets', tamper: 'Include the latest audit chain check', label: 'Vehicle file packet for {tag}',
  },
};
