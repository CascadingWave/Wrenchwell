/**
 * User-facing strings of Run 3 round R2b on the work order screens (WOM-40 custom fields on scr-wom-add and -detail, and
 * the per-type requirement settings on scr-wom-type-list). A file of its own so it loads only with the lazily loaded work
 * order screens (work-orders.ts is also read by the menu, so it sits in the initial bundle). English only by decision P3;
 * named placeholders filled with fmt() from core/i18n. Never "compliant".
 */
export const wo2 = {
  fields: {
    title: 'Custom fields', hint: 'Fields your organization added to work orders.', none: 'No custom fields have values.',
    yes: 'Yes', no: 'No', choose: 'Choose one', required: 'Fill in this field.', numberInvalid: 'Enter a number.', dateInvalid: 'Enter a date.',
    choiceInvalid: 'Choose one of the listed values.',
    atStart: 'Needed before work starts.', atCloseout: 'Needed at closeout.', notOffered: '{value} (no longer offered)',
    fieldRetired: '{label} (field no longer in use)', empty: '-',
  },
  start: {
    title: 'Fill in the required fields first',
    body: 'Work cannot start until these fields have values: {fields}. Use Edit details to add them.',
  },
  req: {
    title: 'Custom field requirements', intro: 'Choose which work order custom fields a type requires, and when.',
    caption: 'Custom field requirements', colField: 'Custom field', colType: 'Work order type', colAt: 'Required', colActions: 'Actions',
    field: 'Custom field', type: 'Work order type', at: 'Required', chooseField: 'Choose a field', chooseType: 'Choose a type',
    atLabels: { create: 'When the work order is added', start: 'Before work starts', closeout: 'At closeout' } as Record<string, string>,
    atHint: 'At closeout unless you choose otherwise.',
    add: 'Add requirement', remove: 'Remove', removeName: 'Remove the requirement of {field} for {type}',
    none: 'No type requires a custom field yet.', updated: 'Custom field requirements updated.',
    fieldRequired: 'Choose a field.', typeRequired: 'Choose a type.', dup: 'This field already has a requirement for this type.',
    noFields: 'No work order custom fields yet. Add them under Admin, Custom fields, applying to work orders.',
    readOnly: 'Changes need work_orders.administer.', errorTitle: 'The requirements were not changed', loading: 'Loading custom field requirements...',
    what: 'custom field requirements',
  },
};
