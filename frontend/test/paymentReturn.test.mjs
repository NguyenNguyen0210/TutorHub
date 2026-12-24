import test from 'node:test';
import assert from 'node:assert/strict';
import { createUnverifiedPaymentResult, getPaymentReturnMessage, watchPaymentReturn } from '../src/features/checkout/utils/paymentReturn.js';

const pending = { status: 'Pending', success: false };

function startChecks(t, read, options) {
  t.mock.timers.enable({ apis: ['Date', 'setTimeout'] });
  const check = t.mock.fn(read);
  const results = [];
  const stop = watchPaymentReturn(check, (result, polling) => results.push([result.status, polling]), options);
  t.after(stop);
  return { check, results, stop };
}

test('payment return checks immediately and makes at most ten more reads, three seconds apart', async (t) => {
  const { check, results } = startChecks(t, async () => pending);
  await Promise.resolve();
  assert.deepEqual(results, [['Pending', true]]);
  for (let i = 1; i <= 10; i++) {
    t.mock.timers.tick(2999);
    assert.equal(check.mock.callCount(), i);
    t.mock.timers.tick(1);
    await Promise.resolve();
  }
  assert.deepEqual(results.at(-1), ['Pending', false]);
  t.mock.timers.tick(60_000);
  assert.equal(check.mock.callCount(), 11);
});

test('a manual payment check reads once even when still pending', async (t) => {
  const { check, results } = startChecks(t, async () => pending, { autoPoll: false });
  await Promise.resolve();
  t.mock.timers.tick(60_000);
  assert.deepEqual(results, [['Pending', false]]);
  assert.equal(check.mock.callCount(), 1);
});

test('a suspended page switches to manual checks instead of polling after the deadline', async (t) => {
  const { check, results } = startChecks(t, async () => pending);
  await Promise.resolve();
  t.mock.timers.tick(60_000);
  assert.equal(check.mock.callCount(), 1);
  assert.deepEqual(results.at(-1), ['Pending', false]);
});

test('leaving the payment page cancels the next scheduled poll', async (t) => {
  const { check, stop } = startChecks(t, async () => pending);
  await Promise.resolve();
  stop();
  t.mock.timers.tick(3000);
  assert.equal(check.mock.callCount(), 1);
});

for (const status of ['Completed', 'Failed', 'RefundPending', 'Refunded', 'Unverified']) {
  test(`payment polling stops on ${status}`, async (t) => {
    let first = true;
    const { check, results } = startChecks(t, async () => {
      if (first) { first = false; return pending; }
      if (status === 'Unverified') throw new Error('Network Error');
      return { status, success: status === 'Completed' };
    });
    await Promise.resolve();
    t.mock.timers.tick(3000);
    await Promise.resolve();
    t.mock.timers.tick(60_000);
    assert.deepEqual(results, [['Pending', true], [status, false]]);
    assert.equal(check.mock.callCount(), 2);
  });
}

test('a slow read cannot overlap another check or extend the payment polling window', async (t) => {
  const slow = Promise.withResolvers();
  let reads = 0;
  const { check, results } = startChecks(t, () => ++reads === 1 ? Promise.resolve(pending) : slow.promise);
  await Promise.resolve();
  t.mock.timers.tick(3000);
  t.mock.timers.tick(30_000);
  slow.resolve(pending);
  await Promise.resolve();
  t.mock.timers.tick(3000);
  assert.equal(check.mock.callCount(), 2);
  assert.deepEqual(results.at(-1), ['Pending', false]);
});

test('leaving the page aborts the read and ignores a stale payment result', async (t) => {
  const slow = Promise.withResolvers();
  const { check, results, stop } = startChecks(t, () => slow.promise);
  stop();
  assert.equal(check.mock.calls[0].arguments[0].aborted, true);
  slow.resolve(pending);
  await Promise.resolve();
  t.mock.timers.tick(3000);
  assert.deepEqual(results, []);
  assert.equal(check.mock.callCount(), 1);
});

test('gateway success awaiting confirmation is displayed in Vietnamese without claiming activation', () => {
  assert.equal(getPaymentReturnMessage({ success: true, message: 'Payment completed successfully and is being confirmed.' }, false), 'Thanh toán đã hoàn tất. Hệ thống đang xác nhận giao dịch của bạn.');
});

test('gateway verification failures keep their meaning in Vietnamese', () => {
  assert.match(getPaymentReturnMessage({ success: false, message: 'Invalid security checksum signature.' }, false), /Không thể xác thực/);
  assert.match(getPaymentReturnMessage({ success: false, message: 'Payment was not completed at the payment gateway.' }, false), /chưa được hoàn tất/);
});

test('Vietnamese messages are preserved and unknown English errors have a localized fallback', () => {
  const message = 'Giao dịch nạp tiền chưa được xác nhận hoặc không thành công.';
  assert.equal(getPaymentReturnMessage({ success: false, message }, true), message);
  assert.match(getPaymentReturnMessage({ success: false, message: 'Network Error' }, false), /Chưa thể xác nhận/);
});

test('RefundPending and Refunded Vietnamese server messages are preserved cleanly', () => {
  const pendingMsg = 'Khoản thanh toán đã được ghi nhận nhưng đơn đặt chỗ không còn ở trạng thái chờ thanh toán. Hệ thống đã tạo yêu cầu hoàn tiền.';
  const refundedMsg = 'Khoản thanh toán phát sinh này đã được hệ thống hoàn tiền.';
  assert.equal(getPaymentReturnMessage({ success: false, status: 'RefundPending', message: pendingMsg }, false), pendingMsg);
  assert.equal(getPaymentReturnMessage({ success: false, status: 'Refunded', message: refundedMsg }, false), refundedMsg);
});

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
