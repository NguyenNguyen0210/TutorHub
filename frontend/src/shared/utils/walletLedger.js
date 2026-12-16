const TRANSACTION_LABELS = {
  SessionPayoutCredit: 'Nhận thu nhập buổi học',
  EscrowHoldCredit: 'Ghi nhận học phí tạm giữ',
  EscrowReleaseDebit: 'Tất toán học phí tạm giữ',
  WithdrawalDebit: 'Tạm giữ tiền theo yêu cầu rút',
  WithdrawalReversalCredit: 'Hoàn khoản tiền rút',
  WithdrawalFailedAdjustmentCredit: 'Hoàn tiền rút chưa thành công',
  WithdrawalSuccessSettlement: 'Hoàn tất chuyển tiền rút',
  AdjustmentCredit: 'Điều chỉnh tăng số dư',
  AdjustmentDebit: 'Điều chỉnh giảm số dư',
  DisputeHoldReservationDebit: 'Tạm giữ để xử lý khiếu nại',
  DisputeHoldReleaseCredit: 'Hoàn khoản tạm giữ khiếu nại',
  DisputeRecoveryDebit: 'Điều chỉnh theo kết quả khiếu nại',
  TopUpCredit: 'Nạp tiền vào ví',
  CoursePaymentDebit: 'Thanh toán gói học',
  RefundCredit: 'Hoàn học phí',
};

export function walletTransactionBucket(row) {
  if (row?.balanceBucket === 'Withdrawing' || row?.balanceBucket === 'Pending' || row?.balanceBucket === 'Available') {
    return row.balanceBucket;
  }
  if (row?.type === 'WithdrawalSuccessSettlement') return 'Withdrawing';
  if (row?.type === 'EscrowHoldCredit' || row?.type === 'EscrowReleaseDebit') return 'Pending';
  return 'Available';
}

export function walletTransactionBucketLabel(row) {
  const bucket = walletTransactionBucket(row);
  if (bucket === 'Withdrawing') return 'Số dư chờ rút';
  if (bucket === 'Pending') return 'Số dư tạm giữ';
  return 'Số dư khả dụng';
}

export function walletTransactionLabel(type) {
  return TRANSACTION_LABELS[type] || 'Giao dịch ví';
}

export function walletTransactionDirection(row) {
  // Withdrawing settlements and Pending escrow mutations do not change AvailableBalance;
  // render neutrally so users never mistake escrow/settlement rows for withdrawable cash movement.
  const bucket = walletTransactionBucket(row);
  if (bucket === 'Withdrawing' || bucket === 'Pending') return null;
  if (['Credit', 'Debit'].includes(row?.direction)) return row.direction;
  return row?.type?.endsWith('Credit') ? 'Credit' : row?.type?.endsWith('Debit') ? 'Debit' : null;
}
