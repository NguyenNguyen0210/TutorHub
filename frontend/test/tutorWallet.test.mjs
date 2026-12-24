import test, { describe } from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import { URL } from 'node:url';
import { maskBankAccount, pendingTuition, withdrawalBlocker, walletTransactionBucket, walletTransactionBucketLabel, walletTransactionDirection, walletTransactionLabel, walletTransactionLink } from '../src/features/tutor-wallets/utils/tutorWallet.js';
import { statementIssues } from '../src/features/tutor-wallets/utils/walletStatement.js';
import { findBank } from '../src/shared/config/vietnamBanks.js';
import { isPayoutAccountComplete, normalizeAccountHolder, normalizeAccountNumber, payoutAccountPayload, validatePayoutAccount } from '../src/features/tutor-wallets/utils/payoutAccount.js';
import { payoutPresentation } from '../src/features/sessions/utils/payoutPresentation.js';

describe('tutorWallet', () => {
  test('bank account labels expose at most the final four characters', () => {
    assert.equal(maskBankAccount('1234567890'), '•••• 7890');
    assert.equal(maskBankAccount('1234'), '••••');
    assert.equal(maskBankAccount(null), 'Chưa có tài khoản');
  });

  test('withdrawal eligibility uses available balance directly and requires a complete destination', () => {
    const account = { bankName: 'Bank', accountNumber: '1234567890', accountHolderName: 'Tutor' };
    assert.equal(withdrawalBlocker(50000, 50000, account), null);
    assert.equal(withdrawalBlocker('50000.99', 50000.99, account), null);
    for (const value of ['', 'abc', -1, 49999]) assert.ok(withdrawalBlocker(value, 100000, account));
    assert.ok(withdrawalBlocker(100001, 100000, account));
    assert.ok(withdrawalBlocker(50000, 100000, { ...account, accountHolderName: '' }));
  });

  test('pending tuition excludes gross payouts and refunds without going below zero', () => {
    assert.equal(pendingTuition({ totalPrice: 1000000, releasedAmount: 300000, refundedAmount: 200000 }), 500000);
    assert.equal(pendingTuition({ totalPrice: 1000000, releasedAmount: 900000, refundedAmount: 200000 }), 0);
  });

  test('ledger labels, buckets, and directions follow shared rules for both student and tutor wallets', () => {
    const allTypes = [
      'TopUpCredit',
      'CoursePaymentDebit',
      'RefundCredit',
      'SessionPayoutCredit',
      'EscrowHoldCredit',
      'EscrowReleaseDebit',
      'WithdrawalDebit',
      'WithdrawalReversalCredit',
      'WithdrawalFailedAdjustmentCredit',
      'WithdrawalSuccessSettlement',
      'AdjustmentCredit',
      'AdjustmentDebit',
      'DisputeHoldReservationDebit',
      'DisputeHoldReleaseCredit',
      'DisputeRecoveryDebit',
    ];

    for (const type of allTypes) {
      assert.notEqual(walletTransactionLabel(type), 'Giao dịch ví', `Missing label for ${type}`);
      const expectedBucket = type === 'WithdrawalSuccessSettlement'
        ? 'Withdrawing'
        : (type === 'EscrowHoldCredit' || type === 'EscrowReleaseDebit')
          ? 'Pending'
          : 'Available';
      assert.equal(walletTransactionBucket({ type }), expectedBucket);
    }

    assert.equal(walletTransactionLabel('EscrowHoldCredit'), 'Ghi nhận học phí tạm giữ');
    assert.equal(walletTransactionLabel('EscrowReleaseDebit'), 'Tất toán học phí tạm giữ');
    assert.equal(walletTransactionBucketLabel({ type: 'EscrowHoldCredit' }), 'Số dư tạm giữ');
    assert.equal(walletTransactionDirection({ type: 'EscrowHoldCredit', direction: 'Credit' }), null);
    assert.equal(walletTransactionDirection({ type: 'EscrowReleaseDebit', direction: 'Debit' }), null);

    assert.equal(walletTransactionLabel('SessionPayoutCredit'), 'Nhận thu nhập buổi học');
    assert.equal(walletTransactionDirection({ type: 'WithdrawalSuccessSettlement', direction: 'Debit' }), null);
    assert.equal(walletTransactionDirection({ type: 'WithdrawalSuccessSettlement', balanceBucket: 'Withdrawing', direction: 'Debit' }), null);
    assert.equal(walletTransactionBucketLabel({ type: 'WithdrawalSuccessSettlement' }), 'Số dư chờ rút');
    assert.equal(walletTransactionBucketLabel({ type: 'WithdrawalDebit' }), 'Số dư khả dụng');
    assert.equal(walletTransactionDirection({ type: 'WithdrawalDebit' }), 'Debit');
    assert.equal(walletTransactionDirection({ type: 'SessionPayoutCredit' }), 'Credit');
    assert.equal(walletTransactionLink({ referenceType: 'Session', referenceId: 'session-id' }), '/tutor/sessions/session-id');
    assert.equal(walletTransactionLink({ referenceType: 'Withdrawal', referenceId: 'withdraw-id' }), '/tutor/wallet?recordId=withdraw-id');
    assert.equal(walletTransactionLink({ referenceType: 'Booking', referenceId: 'booking-id' }), null);
  });

  test('statementIssues isolates Withdrawing and Pending rows from Available balance chain', () => {
    const items = [
      { id: 'payout-avail', type: 'SessionPayoutCredit', balanceBucket: 'Available', direction: 'Credit', amount: 270000, balanceBefore: 300000, balanceAfter: 570000 },
      { id: 'payout-escrow', type: 'EscrowReleaseDebit', balanceBucket: 'Pending', direction: 'Debit', amount: 300000, balanceBefore: 900000, balanceAfter: 600000 },
      { id: 'activate-escrow', type: 'EscrowHoldCredit', balanceBucket: 'Pending', direction: 'Credit', amount: 900000, balanceBefore: 0, balanceAfter: 900000 },
      { id: 'settle', type: 'WithdrawalSuccessSettlement', balanceBucket: 'Withdrawing', direction: 'Debit', amount: 200000, balanceBefore: 200000, balanceAfter: 0 },
      { id: 'hold', type: 'WithdrawalDebit', balanceBucket: 'Available', direction: 'Debit', amount: 200000, balanceBefore: 500000, balanceAfter: 300000 },
    ];
    const issues = statementIssues(items, { availableBalance: 570000, pendingBalance: 600000, withdrawingBalance: 0 }, 1);
    assert.equal(issues.size, 0);
  });

  test('SignedAmount handles null direction neutrally and StudentWallet uses shared walletTransactionDirection', () => {
    const signedAmountSource = fs.readFileSync(new URL('../src/shared/components/common/SignedAmount.jsx', import.meta.url), 'utf8');
    assert.match(signedAmountSource, /direction !== 'Credit' && direction !== 'Debit'/);

    const studentWalletSource = fs.readFileSync(new URL('../src/features/student-wallets/pages/StudentWallet.jsx', import.meta.url), 'utf8');
    assert.match(studentWalletSource, /walletTransactionDirection\(item\)/);
    assert.doesNotMatch(studentWalletSource, /direction=\{item\.direction\}/);
  });

  test('withdrawalBlocker respects dynamic minWithdrawalAmount from backend', () => {
    const account = {
      bankName: 'VCB',
      accountNumber: '1234567890',
      accountHolderName: 'Nguyen Van A',
    };
    assert.match(withdrawalBlocker(80000, 500000, account, 100000), /100\.000/);
    assert.equal(withdrawalBlocker(100000, 500000, account, 100000), null);
  });
});

describe('payoutAccount', () => {
  const valid = { bankName: 'Vietcombank', bankCode: 'VCB', accountNumber: '0123456789', accountHolderName: 'NGUYEN VAN A' };

  test('payout account is only complete when all three required fields are present', () => {
    assert.equal(isPayoutAccountComplete(valid), true);
    assert.equal(isPayoutAccountComplete(null), false);
    assert.equal(isPayoutAccountComplete({}), false);
    for (const key of ['bankName', 'accountNumber', 'accountHolderName']) {
      assert.equal(isPayoutAccountComplete({ ...valid, [key]: '   ' }), false, key);
    }
  });

  test('validation mirrors the backend length limits and account-number shape', () => {
    assert.deepEqual(validatePayoutAccount(valid), {});
    assert.ok(validatePayoutAccount({ ...valid, bankName: '' }).bankName);
    assert.ok(validatePayoutAccount({ ...valid, accountNumber: '' }).accountNumber);
    assert.ok(validatePayoutAccount({ ...valid, accountNumber: '12345' }).accountNumber);
    assert.ok(validatePayoutAccount({ ...valid, accountNumber: '1234abcd' }).accountNumber);
    assert.ok(validatePayoutAccount({ ...valid, accountHolderName: '' }).accountHolderName);
    assert.ok(validatePayoutAccount({ ...valid, accountHolderName: 'NGUYEN 123' }).accountHolderName);
    assert.ok(validatePayoutAccount({ ...valid, bankName: 'x'.repeat(101) }).bankName);
    assert.ok(validatePayoutAccount({ ...valid, accountHolderName: 'A'.repeat(151) }).accountHolderName);
  });

  test('payload normalises whitespace, casing and resolves bankName from bankCode', () => {
    assert.deepEqual(
      payoutAccountPayload({ bankCode: 'TCB', accountNumber: ' 0123 456 789 ', accountHolderName: ' nguyen van a ' }),
      { bankName: 'Techcombank', bankCode: 'TCB', accountNumber: '0123456789', accountHolderName: 'NGUYEN VAN A' },
    );
    assert.equal(normalizeAccountNumber('12 34\t56'), '123456');
    assert.equal(normalizeAccountHolder('  le thi b  '), 'LE THI B');
  });

  test('unknown bank codes are preserved instead of being silently dropped', () => {
    const payload = payoutAccountPayload({ bankCode: 'XYZ', accountNumber: '0123456789', accountHolderName: 'TRAN B' });
    assert.equal(payload.bankCode, 'XYZ');
    assert.equal(payload.bankName, 'XYZ');
  });

  test('bank lookup accepts either code or display name', () => {
    assert.equal(findBank('VCB')?.name, 'Vietcombank');
    assert.equal(findBank('vietcombank')?.code, 'VCB');
    assert.equal(findBank('  MBBank ')?.code, 'MB');
    assert.equal(findBank('not-a-bank'), null);
    assert.equal(findBank(''), null);
  });
});

describe('payoutPresentation', () => {
  const now = Date.parse('2026-12-15T00:00:00Z');
  const session = { id: 's', status: 'AwaitingPayout', gracePeriodEndsAt: new Date(now).toISOString() };

  test('payout distinguishes grace, dispute, waiting, and released even with stale status', () => {
    assert.equal(payoutPresentation(session, now - 1).state, 'grace');
    assert.equal(payoutPresentation(session, now).state, 'waiting');
    assert.equal(payoutPresentation({ ...session, hasIssueReport: true }, now).state, 'dispute');
    assert.equal(payoutPresentation({ ...session, isPayoutReleased: true }, now).state, 'released');
    assert.equal(payoutPresentation({ status: 'Scheduled' }, now).state, 'unpaid');
  });

  test('blocked payout is private, distinct from dispute, and clears on fresh DTO', () => {
    const blocked = { ...session, payoutBlockedReason: 'pending balance 123456' };
    const view = payoutPresentation(blocked, now);
    assert.deepEqual(view, { state: 'blocked', label: 'Đang đối soát giao dịch' });
    assert.equal(payoutPresentation({ ...blocked, payoutBlockedReason: null }, now).state, 'waiting');
    assert.equal(payoutPresentation({ ...blocked, isPayoutReleased: true }, now).state, 'released');
  });
});
