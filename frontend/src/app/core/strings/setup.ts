/**
 * First-time account setup as one 3-step flow (UX1 Round B; UI Standard v2 section 10.9, P6 wizard 5; mockups
 * scr-wiz-first-time-setup, scr-idn-invitation-accept, scr-idn-mfa-enrol). Step 1 lives on the invitation page; steps 2
 * and 3 live inside sign-in (10.7 exception), which keeps the Run 1 names ("Set up multi-factor sign-in",
 * "Verification code", "Verify code", "I have saved them"). English only by decision P3.
 */
export const setup = {
  resumeSignIn: 'Your account setup is waiting at step 2. For your security, sign in with your password again to continue.',
  steps: 'Account setup steps', step1: 'Set name and password', step2: 'Enrol MFA', step3: 'Save recovery codes',
  step1Title: 'Step 1: Set name and password', step2Title: 'Step 2: Enrol MFA', step3Title: 'Step 3: Save recovery codes',
  title: 'Set up your account', intro: 'You were invited to {org} as {email}. Set your name and password, then set up multi-factor sign-in.',
  fullName: 'Full name', record: 'your account setup', recordCodes: 'your recovery codes',
  nameRequired: 'Full name is required.', passwordRequired: 'New password is required.', fieldError: '{field}: {message}',
  accepting: 'Activating your account...',
  accepted: 'Your password is set. Your account is active; next, set up multi-factor sign-in.',
  readOnly: 'Your account is already active and the invitation link works once, so this step is read only. Change your password later from My account.',
  email: 'Email', password: 'Password', passwordSet: 'Set',
  signOut: 'Sign out',
  shownOnce: 'Your recovery codes were shown once. To make new ones, remove and add your authenticator in My account.',
  myAccount: 'Open My account',
};
