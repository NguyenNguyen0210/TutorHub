/**
 * Student Wallet Service — /api/v1/wallets/me and /api/v1/admin/student-wallets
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
    studentProfileId: raw.studentProfileId ?? null,
    availableBalance: toNumber(raw.availableBalance),
    withdrawingBalance: toNumber(raw.withdrawingBalance ?? raw.reservedBalance),
    reservedBalance: toNumber(raw.withdrawingBalance ?? raw.reservedBalance),
    totalBalance: toNumber(raw.totalBalance),
    minWithdrawalAmount: toNumber(raw.minWithdrawalAmount, 50000),
    updatedAt: raw.updatedAt ?? null,
  };
}

function normalizePaged(raw, normalizeItem = (item) => item) {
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

export const studentWalletService = {
  // Student endpoints
  async getMyWallet({ signal } = {}) {
    const res = await api.get('/wallets/me', { signal });
    return normalizeWallet(res);
  },

  async getStatement({ pageNumber = 1, pageSize = 20, recordId, signal } = {}) {
    const params = { pageNumber, pageSize };
    if (recordId) params.recordId = recordId;
    const res = await api.get('/wallets/me/statement', {
      params,
      signal,
    });
    return normalizePaged(res);
  },

  async createVnPayTopUp({ amount }, idempotencyKey = null) {
    const headers = idempotencyHeaders(idempotencyKey);
    const res = await api.post('/wallets/me/top-up/vnpay', { amount: Number(amount) }, { headers, errorPresentation: 'local' });
    return res;
  },

  async getMyTopUpRequests({ pageNumber = 1, pageSize = 20, recordId, signal, forRecovery = false } = {}) {
    const params = { pageNumber, pageSize };
    if (recordId) params.recordId = recordId;
    const res = await api.get('/wallets/me/top-ups', {
      params,
      signal,
    });
    return forRecovery ? res : normalizePaged(res);
  },

  async requestWithdrawal(payload, idempotencyKey = null) {
    const headers = idempotencyHeaders(idempotencyKey);
    const res = await api.post('/wallets/me/withdrawals', {
      amount: Number(payload.amount),
      bankName: payload.bankName,
      bankCode: payload.bankCode || null,
      accountNumber: payload.accountNumber,
      accountHolderName: payload.accountHolderName,
      note: payload.note || null,
    }, { headers, errorPresentation: 'local' });
    return res;
  },
  async getMyWithdrawals({ pageNumber = 1, pageSize = 20, recordId, signal, forRecovery = false } = {}) {
    const params = { pageNumber, pageSize };
    if (recordId) params.recordId = recordId;
    const res = await api.get('/wallets/me/withdrawals', {
      params,
      signal,
    });
    return forRecovery ? res : normalizePaged(res);
  },

  async payBookingFromWallet(bookingId, idempotencyKey = null) {
    const headers = idempotencyHeaders(idempotencyKey);
    const res = await api.post(`/payments/${bookingId}/wallet`, {}, { headers, errorPresentation: 'local' });
    return res;
  },

  // Admin endpoints
  async adminGetTopUps({ status = null, pageNumber = 1, pageSize = 20, search, recordId, reviewableOnly = false, signal } = {}) {
    const params = { pageNumber, pageSize, search, recordId };
    if (reviewableOnly) params.reviewableOnly = true;
    if (status) params.status = status;
    const res = await api.get('/admin/student-wallets/top-ups', { params, signal });
    return normalizePaged(res);
  },

  async adminConfirmTopUp(id, { adminNote = null } = {}) {
    const res = await api.post(`/admin/student-wallets/top-ups/${id}/confirm`, { adminNote });
    return res;
  },

  async adminRejectTopUp(id, { reason }) {
    const res = await api.post(`/admin/student-wallets/top-ups/${id}/reject`, { reason });
    return res;
  },

  async adminGetWithdrawals({ status = null, pageNumber = 1, pageSize = 20, recordId, signal } = {}) {
    const params = { pageNumber, pageSize, recordId };
    if (status) params.status = status;
    const res = await api.get('/admin/student-wallets/withdrawals', { params, signal });
    return normalizePaged(res);
  },

  async adminProcessWithdrawal(id) {
    const res = await api.post(`/admin/student-wallets/withdrawals/${id}/process`);
    return res;
  },

  async adminCompleteWithdrawal(id, payload = {}, idempotencyKey = null) {
    const res = await api.post(`/admin/student-wallets/withdrawals/${id}/complete`, {
      bankTransferReference: payload.bankTransferReference,
      reconciliationNote: payload.reconciliationNote || null,
    }, { headers: idempotencyHeaders(idempotencyKey) });
    return res;
  },

  async adminFailWithdrawal(id, { reason }) {
    const res = await api.post(`/admin/student-wallets/withdrawals/${id}/fail`, { reason });
    return res;
  },

  async adminFindWallets(search, pageNumber = 1, signal) {
    return normalizePaged(await api.get('/admin/student-wallets', { params: { search, pageNumber }, signal }));
  },

  async adminAdjustWallet({ studentWalletId, amount, direction, reason, referenceId = null, expectedAvailableBalance }, idempotencyKey) {
    const res = await api.post('/admin/student-wallets/adjust', {
      studentWalletId,
      amount: Number(amount),
      direction,
      reason,
      referenceId,
      expectedAvailableBalance,
    }, { headers: idempotencyHeaders(idempotencyKey) });
    return res;
  },
};

export default studentWalletService;
