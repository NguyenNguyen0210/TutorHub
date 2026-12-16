import {
  walletTransactionBucket,
  walletTransactionBucketLabel,
  walletTransactionDirection,
  walletTransactionLabel,
} from '../../../shared/utils/walletLedger.js';

export {
  walletTransactionBucket,
  walletTransactionBucketLabel,
  walletTransactionDirection,
  walletTransactionLabel,
};

export const MIN_TUTOR_WITHDRAWAL = 50000;

export function maskBankAccount(value) {
  const account = String(value || '').trim();
  if (!account) return 'Chưa có tài khoản';
  return account.length <= 4 ? '••••' : `•••• ${account.slice(-4)}`;
}

export function withdrawalBlocker(amount, balance, account, minAmount = MIN_TUTOR_WITHDRAWAL) {
  const value = Number(amount);
  const min = Number(minAmount) > 0 ? Number(minAmount) : MIN_TUTOR_WITHDRAWAL;
  if (!Number.isFinite(value) || value < min) return `Số tiền rút tối thiểu là ${min.toLocaleString('vi-VN')} ₫.`;
  if (value > Number(balance)) return 'Số tiền rút vượt quá số dư có thể rút.';
  if (!account?.bankName?.trim() || !account?.accountNumber?.trim() || !account?.accountHolderName?.trim()) return 'Chưa có đủ thông tin ngân hàng nhận tiền.';
  return null;
}

export function pendingTuition(contract) {
  const total = Math.max(0, Number(contract.totalPrice) || 0);
  const released = Math.max(0, Number(contract.releasedAmount) || 0);
  const refunded = Math.max(0, Number(contract.refundedAmount) || 0);
  return Math.max(0, total - released - refunded);
}

export function walletTransactionLink(row) {
  const reference = row.referenceId;
  if (row.referenceType === 'Session' && reference) return `/tutor/sessions/${encodeURIComponent(reference)}`;
  const withdrawalId = row.withdrawalId || (row.referenceType === 'Withdrawal' ? reference : null);
  return withdrawalId ? `/tutor/wallet?recordId=${encodeURIComponent(withdrawalId)}` : null;
}
