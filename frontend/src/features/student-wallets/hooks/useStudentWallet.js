import { useQuery } from '@tanstack/react-query';
import studentWalletService from '../api/studentWallet.service.js';

export const studentWalletKeys = {
  balance: userId => ['student-wallet', userId],
  historyAll: userId => ['student-wallet', 'history', userId],
  history: (userId, activeTab, page, recordId, bookingId) => [
    'student-wallet',
    'history',
    userId,
    activeTab,
    page,
    recordId ?? null,
    bookingId ?? null,
  ],
};

export function invalidateStudentWallet(queryClient, userId) {
  if (!userId) return Promise.resolve();
  return Promise.all([
    queryClient.invalidateQueries({ queryKey: studentWalletKeys.balance(userId) }),
    queryClient.invalidateQueries({ queryKey: studentWalletKeys.historyAll(userId) }),
  ]);
}

export function useStudentWallet(userId, options = {}) {
  const { enabled = true, ...rest } = options;
  return useQuery({
    queryKey: studentWalletKeys.balance(userId),
    queryFn: ({ signal }) => studentWalletService.getMyWallet({ signal }),
    enabled: Boolean(userId && enabled),
    staleTime: 0,
    refetchOnWindowFocus: 'always',
    ...rest,
  });
}
