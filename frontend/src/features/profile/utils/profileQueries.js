export const profileKeys = {
  account: userId => ['profile', 'account', userId],
  tutorProfile: userId => ['profile', 'tutor', userId],
  settings: (userId, role) => ['profile-settings', userId, role],
};
