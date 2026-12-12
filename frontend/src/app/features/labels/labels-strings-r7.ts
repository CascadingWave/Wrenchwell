/**
 * Run 7 R3 (ONB-R7-3) user-facing strings of the location mode of the label print page (/locations/labels). Lazy: only the label print
 * chunk imports this file (core/strings/labels is in the menu's start-up bundle and is not changed). English only by decision P3.
 */
export const lblR7 = {
  title: 'Print location labels',
  intro: 'Choose a format, preview, then print labels for the chosen locations.',
  crumbLocations: 'Locations',
  crumb: 'Labels',
  step1: '1. Selected locations',
  selected: '{n} locations selected.',
  selectedOne: '1 location selected.',
  copiesHint: 'Labels per location, 1 to 20.',
  emptyTitle: 'No locations selected',
  emptyBody: 'Select one or more locations on the location list, then choose Print labels.',
  openList: 'Open locations',
  previewEmpty: 'Choose a format, then select Print preview.',
  previewHint: 'Each label shows the location name, its path and its short code. The QR code opens the location.',
  notPrinted: 'Not printed',
  skipped: '{name}: {reason}',
  sent: 'Labels sent to print: {n} locations.',
  sentOne: 'Labels sent to print: 1 location.',
};
