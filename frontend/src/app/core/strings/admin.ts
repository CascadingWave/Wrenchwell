/**
 * User-facing strings added by UX1 Round B (UI Standard v2 section 9) for the Run 1 users, roles and My account screens,
 * whose other strings stay in core/i18n (en). English only by decision P3; whole sentences with named placeholders.
 */
export const adm = {
  chip: '{label}: {value}', search: 'Search', status: 'Status', type: 'Type',
  nouns: { users: 'users', roles: 'roles', sessions: 'sessions', factors: 'factors' } as Record<string, string>,
  usersReadOnly: 'Read only for your role. Ask an administrator to invite users.',
  importPeople: 'Import people', // Run 7 R3 (ONB-R7-1)
  rolesReadOnly: 'Read only for your role. Ask an administrator to add roles.',
  invitationSaved: 'Invitation for {email} saved.', userSaved: 'User {name} saved.', roleAssigned: 'Role {role} assigned to {name}.',
  roleSaved: 'Role {name} saved.', noRolesTitle: 'No roles yet', noRolesBody: 'Add the first custom role.', noRolesMatch: 'No roles match these filters',
  factorsCaption: 'Factors', factor: 'Factor', added: 'Added', lastUsed: 'Last used', never: 'Never', syncedPasskey: 'synced passkey',
  passkeyName: 'Passkey name', passkeyNameHint: 'For example the device it is on. At most 60 characters.', addPasskey: 'Add a passkey',
  passkeyAdded: 'Passkey added.', passkeyCancelled: 'The passkey prompt was closed. Nothing was added.', passkeyNoBrowser: 'This browser cannot add passkeys.',
  removeTitle: 'Remove {name}?', removeBody: 'You will no longer be able to sign in with it. This cannot be undone; you can add it again later.', removeConfirm: 'Remove factor',
  factorRemoved: 'Second factor removed.', noSessions: 'No other sessions', noFactors: 'No second factor yet',
};
