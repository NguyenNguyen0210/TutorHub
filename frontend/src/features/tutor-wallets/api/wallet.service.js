/**
 * Wallet Service — /api/v1/wallets/me
 *
 * Verified payloads:
 * - GET  /wallets/me                → WalletDto { id, tutorProfileId, pendingBalance,
 *   availableBalance, withdrawableBalance, pendingWithdrawal, totalBalance, updatedAt }
 * - GET  /wallets/me/withdrawals    → PagedResult<WithdrawalDto>
 * - POST /wallets/me/withdrawals    → 201 WithdrawalDto
 * - GET  /wallets/me/payout-account → TutorPayoutAccountDto
 * - PUT  /wallets/me/payout-account → TutorPayoutAccountDto
 * - GET  /wallets/me/statement      → PagedResult<WalletTransactionDto>
 */
import api from '../../../shared/api/api.js';
import { idempotencyHeaders } from '../../../shared/api/idempotency.js';

function toNumber(value, fallback = 0) {
  const parsed = Number(value);
  return Number.isFinite(parsed) ? parsed : fallback;
}

function normalizeWallet(raw = {}) {
  return {
    id: raw.id ?? null,
    tutorProfileId: raw.tutorProfileId ?? null,
    pendingBalance: toNumber(raw.pendingBalance),
    availableBalance: toNumber(raw.availableBalance),
    withdrawableBalance: toNumber(raw.withdrawableBalance),
    pendingWithdrawal: toNumber(raw.pendingWithdrawal),
    totalBalance: toNumber(raw.totalBalance),
    minWithdrawalAmount: toNumber(raw.minWithdrawalAmount, 50000),
    updatedAt: raw.updatedAt ?? null,
  };
}

function normalizePaged(raw, normalizeItem) {
  const source = Array.isArray(raw?.items) ? raw.items : [];
  const items = source.map(normalizeItem);
  return {
    items,
    totalCount: toNumber(raw?.totalCount, items.length),
    pageNumber: toNumber(raw?.pageNumber, 1),
    pageSize: toNumber(raw?.pageSize, items.length),
    totalPages: toNumber(raw?.totalPages, items.length > 0 ? 1 : 0),
    hasPreviousPage: Boolean(raw?.hasPreviousPage),
    hasNextPage: Boolean(raw?.hasNextPage),
  };
}

export const walletService = {
  /** GET /wallets/me → WalletDto */
  async getMyWallet() {
    const res = await api.get('/wallets/me');
    return normalizeWallet(res);
  },

  /** GET /wallets/me/payout-account → TutorPayoutAccountDto */
  async getPayoutAccount() {
    const res = await api.get('/wallets/me/payout-account');
    return res ?? null;
  },

  /**
   * PUT /wallets/me/payout-account
   * Body: { bankName, bankCode, accountNumber, accountHolderName }
   */
  async updatePayoutAccount(payload) {
    return api.put('/wallets/me/payout-account', payload, { errorPresentation: 'local' });
  },

  /**
   * GET /wallets/me/withdrawals → PagedResult<WithdrawalDto>
   */
  async getWithdrawals({ status = null, pageNumber = 1, pageSize = 10, forRecovery = false } = {}) {
    const params = { pageNumber, pageSize };
    if (status) params.status = status;
    const res = await api.get('/wallets/me/withdrawals', { params });
    return forRecovery ? res : normalizePaged(res, (item) => item);
  },

  /**
   * POST /wallets/me/withdrawals → 201 Created + WithdrawalDto
   * Body: { amount, bankName, bankCode, accountNumber, accountHolderName, note }
   */
  async createWithdrawal(payload, idempotencyKey = null) {
    const headers = idempotencyHeaders(idempotencyKey);
    return api.post('/wallets/me/withdrawals', payload, { headers, errorPresentation: 'local' });
  },

  /**
   * GET /wallets/me/statement → PagedResult<WalletTransactionDto>
   * Params: { fromDate, toDate, pageNumber, pageSize }
   */
  async getWalletStatement({ fromDate = null, toDate = null, pageNumber = 1, pageSize = 20 } = {}) {
    const params = { pageNumber, pageSize };
    if (fromDate) params.fromDate = fromDate;
    if (toDate) params.toDate = toDate;
    const res = await api.get('/wallets/me/statement', { params });
    return res;
  },
};

export default walletService;
