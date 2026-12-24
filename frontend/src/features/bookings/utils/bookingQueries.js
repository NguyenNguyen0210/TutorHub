import { enrollmentKeys } from '../../enrollments/hooks/useMyEnrollments.js';
import { sessionKeys } from '../../sessions/hooks/useMySessions.js';
import { invalidateStudentWallet, studentWalletKeys } from '../../student-wallets/hooks/useStudentWallet.js';
import { invalidateTutorWallet } from '../../tutor-wallets/hooks/useTutorWallet.js';

export const bookingKeys = {
  listAll: userId => ['student-bookings', userId],
  list: (userId, status, page) => ['student-bookings', userId, status, page],
  detail: (userId, bookingId) => ['booking', userId, bookingId],
  service: serviceId => ['service', serviceId],
};

export function invalidateAfterBookingCreated(queryClient, userId, bookingId) {
  if (!userId) return Promise.resolve();
  const tasks = [queryClient.invalidateQueries({ queryKey: bookingKeys.listAll(userId) })];
  if (bookingId) {
    tasks.push(queryClient.invalidateQueries({ queryKey: bookingKeys.detail(userId, bookingId) }));
  }
  return Promise.all(tasks);
}

export function invalidateAfterBookingCancelled(queryClient, userId, bookingId) {
  if (!userId) return Promise.resolve();
  const tasks = [queryClient.invalidateQueries({ queryKey: bookingKeys.listAll(userId) })];
  if (bookingId) {
    tasks.push(queryClient.invalidateQueries({ queryKey: bookingKeys.detail(userId, bookingId) }));
  }
  return Promise.all(tasks);
}

export function invalidateAfterBookingPaid(queryClient, userId, bookingId, { includeWalletBalance = true } = {}) {
  if (!userId) return Promise.resolve();
  const tasks = [
    queryClient.invalidateQueries({ queryKey: bookingKeys.listAll(userId) }),
    queryClient.invalidateQueries({ queryKey: enrollmentKeys.list(userId) }),
    queryClient.invalidateQueries({ queryKey: sessionKeys.list(userId) }),
    queryClient.invalidateQueries({ queryKey: ['student-schedule', userId] }),
    queryClient.invalidateQueries({ queryKey: studentWalletKeys.historyAll(userId) }),
  ];
  if (includeWalletBalance) {
    tasks.push(queryClient.invalidateQueries({ queryKey: studentWalletKeys.balance(userId) }));
  }
  if (bookingId) {
    tasks.push(queryClient.invalidateQueries({ queryKey: bookingKeys.detail(userId, bookingId) }));
  }
  return Promise.all(tasks);
}

export function invalidateAfterEnrollmentCancelled(
  queryClient,
  userId,
  enrollmentId,
  { isTutor = false, skipDetail = false } = {},
) {
  if (!userId) return Promise.resolve();
  const tasks = [
    queryClient.invalidateQueries({ queryKey: enrollmentKeys.list(userId) }),
    queryClient.invalidateQueries({ queryKey: sessionKeys.list(userId) }),
    queryClient.invalidateQueries({ queryKey: ['student-schedule', userId] }),
    isTutor ? invalidateTutorWallet(queryClient, userId) : invalidateStudentWallet(queryClient, userId),
  ];
  if (!skipDetail && enrollmentId) {
    tasks.push(queryClient.invalidateQueries({ queryKey: enrollmentKeys.detail(userId, enrollmentId) }));
  }
  return Promise.all(tasks);
}
