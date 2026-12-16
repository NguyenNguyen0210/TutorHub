import test from 'node:test';
import assert from 'node:assert/strict';
import { sessionReportAction } from '../src/features/sessions/utils/sessionReportAction.js';
import { descriptionError } from '../src/features/disputes/utils/disputeValidation.js';

const deadline = Date.parse('2026-12-15T12:00:00Z');
const session = {
  id: 'a/b', status: 'AwaitingPayout', endAt: '2026-12-15T00:00:00Z',
  gracePeriodEndsAt: '2026-12-15T19:00:00+07:00',
};

test('creation closes exactly at the deadline even before payout updates', () => {
  const open = sessionReportAction(session, deadline - 1);
  assert.equal(open.canCreate, true);
  assert.equal(open.href, '/student/disputes/new?sessionId=a%2Fb');
  for (const now of [deadline, deadline + 1]) {
    const closed = sessionReportAction(session, now);
    assert.equal(closed.canCreate, false);
    assert.equal(closed.href, null);
    assert.ok(closed.reason);
  }
});

test('missing or malformed deadline and released payout block creation', () => {
  for (const change of [{ gracePeriodEndsAt: null }, { gracePeriodEndsAt: 'invalid' }, { isPayoutReleased: true }]) {
    const action = sessionReportAction({ ...session, ...change }, deadline - 1);
    assert.equal(action.canCreate, false);
    assert.ok(action.reason);
  }
});

test('existing reports remain accessible without allowing another submission', () => {
  for (const now of [deadline - 1, deadline + 1]) {
    const action = sessionReportAction({ ...session, hasIssueReport: true }, now);
    assert.equal(action.href, '#session-protection');
    assert.equal(action.canCreate, false);
  }
});

test('description accepts 20 through 2000 characters after trimming', () => {
  for (const n of [0, 19, 2001]) assert.ok(descriptionError('  ' + 'x'.repeat(n) + '  '));
  for (const n of [20, 2000]) assert.equal(descriptionError('  ' + 'x'.repeat(n) + '  '), '');
});

test('description counts inner line breaks and UTF-16 units but ignores pasted outer whitespace', () => {
  const draft = '  ' + 'a'.repeat(1997) + '\n😀';
  assert.equal(descriptionError(draft + '\n\t'), '');
  assert.ok(descriptionError(draft + 'Z'));
  assert.equal(descriptionError('😀'.repeat(10)), '');
  assert.ok(descriptionError('😀'.repeat(9) + 'a'));
});
