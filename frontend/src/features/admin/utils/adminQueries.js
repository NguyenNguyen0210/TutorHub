export const adminQueryKeys = {
  statsAll: userId => ['admin-stats', userId],
  stats: (userId, period) => ['admin-stats', userId, period],
  withdrawalsAll: userId => ['admin-withdrawals', userId],
  studentWalletsAll: userId => ['admin-student-wallets', userId],
  studentWalletsList: (userId, tab, filters) => ['admin-student-wallets', userId, tab, filters],
  studentWalletsSearchAll: userId => ['admin-student-wallets', userId, 'search'],
  studentWalletsSearch: (userId, search, page) => ['admin-student-wallets', userId, 'search', search, page],
};

export function invalidateAdminStats(queryClient, userId) {
  if (!userId) return Promise.resolve();
  return queryClient.invalidateQueries({ queryKey: adminQueryKeys.statsAll(userId) });
}

const REFUND_SETTLEMENT_KEYS = [
  'admin-transaction',
  'admin-transactions',
  'admin-transaction-related',
  'admin-disputes',
  'admin-disputes-summary',
  'admin-dispute-detail',
  'admin-revenue-overview',
  'admin-revenue-chart',
  'admin-audit-logs',
];

export function invalidateAfterRefundSettlement(queryClient, userId) {
  const tasks = REFUND_SETTLEMENT_KEYS.map(key => queryClient.invalidateQueries({ queryKey: [key] }));
  if (userId) {
    tasks.push(invalidateAdminStats(queryClient, userId));
  }
  return Promise.all(tasks);
}
