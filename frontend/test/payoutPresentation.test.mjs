import test from 'node:test';
import assert from 'node:assert/strict';
import { payoutPresentation } from '../src/features/sessions/utils/payoutPresentation.js';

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
