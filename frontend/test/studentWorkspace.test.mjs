import test, { describe } from 'node:test';
import assert from 'node:assert/strict';
import { summarizeTuition } from '../src/features/bookings/utils/studentDashboard.js';
import { validateWithdrawal, isValidTopUp } from '../src/features/student-wallets/utils/walletAmounts.js';
import { getHoldingSeconds, hasBookingExpired, walletFunding } from '../src/features/checkout/utils/checkout.js';

describe('studentDashboard', () => {
  test('new active course retains its full tuition in escrow', () => {
    assert.deepEqual(summarizeTuition([{ status: 'Active', totalPrice: 3450000, releasedAmount: 0 }]), {
      totalTuition: 3450000, escrowReleased: 0, escrowRefunded: 0, escrowRemaining: 3450000,
    });
  });

  test('completed contracts remain in original tuition and disbursement totals', () => {
    const summary = summarizeTuition([
      { status: 'Active', totalPrice: 300, releasedAmount: 100 },
      { status: 'Completed', totalPrice: 200, releasedAmount: 200 },
      { status: 'Pending', totalPrice: 900 },
    ]);
    assert.deepEqual(summary, { totalTuition: 500, escrowReleased: 300, escrowRefunded: 0, escrowRemaining: 200 });
  });

  test('successful refunds are not counted as remaining escrow; empty dashboard is zero', () => {
    const summary = summarizeTuition([{ status: 'Cancelled', totalPrice: 300, releasedAmount: 100, refundedAmount: 200 }]);
    assert.equal(summary.escrowRemaining, 0);
    assert.equal(summary.escrowRefunded, 200);
    assert.equal(summarizeTuition([]).totalTuition, 0);
  });
});

describe('studentWithdrawal', () => {
  test('withdrawals accept exact amounts through the available balance, including Vietnamese decimals', () => {
    for (const input of ['50000', '55000', '50000.01', '50000,01', '55000.5', '60000.09']) {
      assert.deepEqual(validateWithdrawal(input, 50000, 60000.09), {
        amount: Number(input.replace(',', '.')), error: null,
      });
    }
    assert.equal(validateWithdrawal('25000', 25000, 25000).amount, 25000);
  });

  test('withdrawals reject malformed, over-precision and out-of-range amounts without truncation', () => {
    for (const input of ['', ' ', '0', '-50000', '5e4', 'NaN', 'Infinity', '50.000,01', '50000.123', '50000,123',
      '49999.99', '60000.10', '50000abc']) {
      const result = validateWithdrawal(input, 50000, 60000.09);
      assert.ok(result.error, input);
      assert.equal(result.amount, null);
    }
    assert.ok(validateWithdrawal('55000', 60000, 70000).error);
    assert.ok(validateWithdrawal('10000000000', 50000, 10000000000).error);
  });

  test('VNPay top-ups accept only whole VND within the API range', () => {
    for (const value of [10000, 10001, 999999999999]) assert.equal(isValidTopUp(value), true);
    for (const value of [9999, 10000.01, 1000000000000, NaN, Infinity]) assert.equal(isValidTopUp(value), false);
  });
});

describe('checkout', () => {
  test('checkout keeps the exact shortfall and suggests whole VND only when needed', () => {
    for (const [balance, shortfall, suggestedTopUp] of [
      [123456.67, 376543.33, 376544],
      [499999.99, 0.01, 10000],
      [490000, 10000, 10000],
      [489999.99, 10000.01, 10001],
      [500000, 0, 0],
      [500001, 0, 0],
      [0, 500000, 500000],
    ]) {
      assert.deepEqual(walletFunding(500000, balance), { shortfall, suggestedTopUp });
    }
    assert.deepEqual(walletFunding(65536.01, 1.01), { shortfall: 65535, suggestedTopUp: 65535 });
  });

  const now = Date.parse('2026-11-02T03:00:00Z');

  test('hold uses the absolute server deadline, including elapsed time in a sleeping tab', () => {
    const deadline = '2026-11-02T03:15:00Z';
    assert.equal(getHoldingSeconds(deadline, now), 900);
    assert.equal(getHoldingSeconds(deadline, now + 603000), 297);
    assert.equal(getHoldingSeconds(deadline, now + 899500), 1);
    assert.equal(getHoldingSeconds(deadline, now + 900000), 0);
    assert.equal(getHoldingSeconds(deadline, now + 1000000), 0);
  });

  test('checkout cannot pay without a valid unexpired deadline', () => {
    for (const value of [null, undefined, '', 'invalid']) {
      assert.equal(getHoldingSeconds(value, now), 0);
      assert.equal(hasBookingExpired({ status: 'Holding', holdingExpiresAt: value }, now), true);
    }
    const booking = { status: 'Holding', holdingExpiresAt: '2026-11-02T03:15:00Z' };
    assert.equal(hasBookingExpired(booking, now), false);
    assert.equal(hasBookingExpired(booking, now + 900000), true);
    assert.equal(hasBookingExpired({ ...booking, status: 'Expired' }, now), true);
    assert.equal(hasBookingExpired({ ...booking, status: 'Cancelled' }, now), true);
  });
});
