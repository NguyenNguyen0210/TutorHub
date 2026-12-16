import test from 'node:test';
import assert from 'node:assert/strict';
import { createUnverifiedPaymentResult } from '../src/features/checkout/utils/paymentReturn.js';
import { assertMinNotice, MIN_NOTICE_HOURS } from '../src/features/sessions/utils/scheduling.js';
import { scheduleConflicts } from '../src/features/sessions/utils/recurringSchedule.js';
import { withdrawalBlocker } from '../src/features/tutor-wallets/utils/tutorWallet.js';

test('createUnverifiedPaymentResult never copies URL parameters as verified receipt data', () => {
  const result = createUnverifiedPaymentResult(new Error('Network Error'));
  assert.equal(result.success, false);
  assert.equal(result.status, 'Unverified');
  assert.equal(result.bookingId, null);
  assert.equal(result.merchantReference, null);
  assert.equal(result.transactionNo, null);
  assert.equal(result.amount, null);
  assert.equal(result.message, 'Network Error');
});

test('assertMinNotice and scheduleConflicts share the same MIN_NOTICE_HOURS rule', () => {
  const now = Date.UTC(2026, 11, 15, 10, 0, 0);
  const tooSoon = new Date(now + (MIN_NOTICE_HOURS * 60 - 1) * 60 * 1000).toISOString();
  const validStart = new Date(now + (MIN_NOTICE_HOURS * 60 + 10) * 60 * 1000).toISOString();
  const validEnd = new Date(now + (MIN_NOTICE_HOURS * 60 + 70) * 60 * 1000).toISOString();

  const expectedError = assertMinNotice(tooSoon, now);
  assert.ok(expectedError);
  const conflicts = scheduleConflicts(
    [{ sessionId: 's-1', startAt: tooSoon, endAt: validEnd }],
    [],
    now,
    [],
  );
  assert.equal(conflicts['s-1'], expectedError);

  const okConflicts = scheduleConflicts(
    [{ sessionId: 's-2', startAt: validStart, endAt: validEnd }],
    [],
    now,
    [],
  );
  assert.deepEqual(okConflicts, {});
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
