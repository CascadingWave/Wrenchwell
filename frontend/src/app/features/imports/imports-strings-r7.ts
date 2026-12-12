/**
 * Run 7 R3 (ONB-R7-5, ONB-R7-7) user-facing strings of the import wizard's column mapping and the batch's "Columns mapped" list. Lazy: only
 * features/imports imports this file. English only by decision P3; whole sentences with named placeholders, filled with fmt().
 */
export const impR7 = {
  notNeeded: "The file's headers match the template. No column mapping is needed.",
  mapTitle: "Match the file's columns",
  mapIntro: 'Choose the template column each file column fills, or ignore it. Nothing is uploaded until you select Next.',
  caption: 'Column mapping',
  fileCol: 'File column',
  templateCol: 'Template column',
  selectFor: 'Template column for {header}',
  ignore: 'Ignore this column',
  requiredMark: '{column} (required)',
  missing: 'Map a file column to each required column: {list}.',
  twice: 'Two file columns fill {column}. Choose one.',
  ignoreBlocked: 'This column has the name of a template column. Rename it in the file to leave it out.',
  sameHeader: 'Two columns of the file have the header "{header}". Rename one in the file.',
  reading: 'Reading the header row of the file.',
  mappedTitle: 'Columns mapped',
  /** Shown only when a refusal carries neither field messages nor a detail. */
  refused: 'The file was refused. Check it against the template and try again.',
};
