import test from 'node:test';
import assert from 'node:assert/strict';
import { formatCurrency, formatVndNumber } from '../src/shared/utils/money.js';

test('VND amounts preserve up to two decimal places without padding', () => {
  for (const [value, expected] of [
    [0, '0'], [0.01, '0,01'], [100000, '100.000'], [100000.5, '100.000,5'],
    ['49999.99', '49.999,99'], [-100000.01, '-100.000,01'], [9999999999.99, '9.999.999.999,99'],
  ]) {
    assert.equal(formatVndNumber(value), expected);
    assert.equal(formatCurrency(value).replace(/\s/g, ' '), expected + ' ₫');
  }
  assert.equal(formatVndNumber(123456.78, 0), '123.457');
  for (const value of [NaN, null, undefined, Infinity]) assert.equal(formatVndNumber(value), '0');
});
