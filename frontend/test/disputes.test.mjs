import test, { describe } from 'node:test';
import assert from 'node:assert/strict';
import { filterDisputes, lastDisputeActivity } from '../src/features/disputes/utils/disputeList.js';
import { sessionReportAction } from '../src/features/sessions/utils/sessionReportAction.js';
import { descriptionError } from '../src/features/disputes/utils/disputeValidation.js';

describe('disputeList', () => {
  test('case search matches Vietnamese participant, course and localized reason without changing submitted content', () => {
    const items = [{ id: 'a', status: 'Open', studentName: 'Ngô Thảo Vy', serviceTitle: 'Bứt phá Vật lý 12', reason: 'TutorNoShow', description: 'Original description!?!' }];
    for (const term of ['ngo thao vy', 'vat ly', 'khong tham gia']) assert.equal(filterDisputes(items, 'all', term).length, 1);
    assert.equal(filterDisputes(items, 'closed', '').length, 0);
    assert.equal(items[0].description, 'Original description!?!');
  });
  test('financial intervention cases stay in progress, and finished cases remain closed', () => {
    const items = ['Open', 'UnderReview', 'RequiresAdminFinancialIntervention', 'RequiresAdminRefundSettlement', 'Resolved', 'Dismissed'].map(status => ({ id: status, status }));
    assert.equal(filterDisputes(items, 'review', '').length, 3);
    assert.equal(filterDisputes(items, 'closed', '').length, 2);
    assert.equal(filterDisputes(items, 'active', '').length, 4);
    assert.equal(filterDisputes(items, 'Open', '').length, 1);
  });
  test('latest activity reflects real responses, evidence and resolution timestamps; unknown timestamps are ignored', () => {
    const item = { id: 'a', createdAt: '2026-11-01T10:00:00Z', updatedAt: 'invalid', responses: [{ createdAt: '2026-11-02T10:00:00Z' }], evidences: [{ createdAt: '2026-11-03T10:00:00Z' }] };
    assert.equal(lastDisputeActivity(item), '2026-11-03T10:00:00Z');
    const newer = { id: 'b', createdAt: '2026-11-01T10:00:00Z', resolvedAt: '2026-11-04T10:00:00Z' };
    assert.deepEqual(filterDisputes([item, newer], 'all', '').map(value => value.id), ['b', 'a']);
    assert.equal(lastDisputeActivity({}), null);
  });
});

describe('disputeValidation', () => {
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
});
