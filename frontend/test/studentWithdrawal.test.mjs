import test from 'node:test';
import assert from 'node:assert/strict';
import { validateWithdrawal, isValidTopUp } from '../src/features/student-wallets/utils/walletAmounts.js';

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
