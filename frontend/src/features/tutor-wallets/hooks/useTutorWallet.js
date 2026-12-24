import { useQuery } from '@tanstack/react-query';
import walletService from '../api/wallet.service.js';

export const tutorWalletKeys = {
  all: userId => ['tutor-wallet', userId],
  balance: userId => ['tutor-wallet', userId, 'balance'],
  historyAll: userId => ['tutor-wallet', userId, 'history'],
  history: (userId, tab, page, pageSize, recordId) => [
    'tutor-wallet',
    userId,
    'history',
    tab,
    page,
    pageSize,
    recordId ?? null,
  ],
  payoutAccount: userId => ['tutor-payout-account', userId],
};

export function invalidateTutorWallet(queryClient, userId) {
  if (!userId) return Promise.resolve();
  return queryClient.invalidateQueries({ queryKey: tutorWalletKeys.all(userId) });
}

export function useTutorWallet(userId, options = {}) {
  const { enabled = true, ...rest } = options;
  return useQuery({
    queryKey: tutorWalletKeys.balance(userId),
    queryFn: ({ signal }) => walletService.getMyWallet({ signal }),
    enabled: Boolean(userId && enabled),
    staleTime: 0,
    refetchOnWindowFocus: 'always',
    ...rest,
  });
}

export function useTutorPayoutAccount(userId, options = {}) {
  const { enabled = true, ...rest } = options;
  return useQuery({
    queryKey: tutorWalletKeys.payoutAccount(userId),
    queryFn: ({ signal }) => walletService.getPayoutAccount({ signal }),
    enabled: Boolean(userId && enabled),
    ...rest,
  });
}
