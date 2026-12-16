export function resolveSessionRevalidation({ userAtStart, currentUser, serverUser }) {
  if (!userAtStart || !currentUser || currentUser !== userAtStart) {
    return { action: 'ignore' };
  }

  if (!serverUser || (!serverUser.userId && !serverUser.id)) {
    return { action: 'logout' };
  }

  const startUserId = userAtStart.id ?? userAtStart.userId;
  const serverUserId = serverUser.id ?? serverUser.userId;
  if (startUserId && serverUserId && String(serverUserId) !== String(startUserId)) {
    return { action: 'ignore' };
  }

  if (serverUser.status === 'Suspended' || serverUser.status === 'Banned') {
    return { action: 'logout' };
  }

  return {
    action: 'update',
    user: {
      ...currentUser,
      role: serverUser.role,
      fullName: serverUser.fullName,
      name: serverUser.fullName,
      avatarUrl: serverUser.avatarUrl ?? currentUser.avatarUrl,
      idProfile: serverUser.idProfile ?? currentUser.idProfile,
      tutorProfileId: serverUser.role === 'Tutor' ? (serverUser.idProfile ?? currentUser.tutorProfileId) : null,
    },
  };
}
