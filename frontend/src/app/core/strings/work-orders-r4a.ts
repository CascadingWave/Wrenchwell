/**
 * User-facing strings Run 3 round R4a adds to the work order screens (WOM-01 "Start from template", the checklist picker of
 * scr-wom-add, the links to Checklist templates). Kept apart from core/strings/work-orders.ts because that file is read by
 * the shell menu (initial bundle); this one is imported only by lazily loaded work order pages. English only by decision P3.
 */
export const wo4 = {
  add: {
    createFrom: 'Create from', scratch: 'Scratch', template: 'Template', chooseTemplate: 'Choose a template', templateRequired: 'Choose a template.',
    templateHint: 'The template fills in the title, description, type, priority and checklist. You can change them before saving.',
    noTemplates: 'No work order templates yet. They are added under Checklist templates.',
    templateChecklist: 'Checklist from the template: {name}.',
    checklists: 'Checklists', checklistsHint: 'More than one checklist fits this work order. Choose one or more; nothing is added without your choice.',
    auto: 'Added automatically: {names}.', single: 'Checklist added: {name}.',
  },
  links: { checklistTemplates: 'Checklist templates' },
};
