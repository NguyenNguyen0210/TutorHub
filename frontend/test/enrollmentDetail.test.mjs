import test from 'node:test';
import assert from 'node:assert/strict';
import { api, ApiError } from '../src/shared/api/api.js';
import { enrollmentService as service } from '../src/features/enrollments/api/enrollment.service.js';

const detail = {
  id: 'course', studentName: 'Student', tutorName: 'Tutor', studentAvatarUrl: null,
  tutorAvatarUrl: null, releasedAmount: 0, refundedAmount: 0, sessions: [],
};

test('complete detail requires only one GET, including zero amounts and null avatars', async t => {
  const get = t.mock.method(api, 'get', async () => detail);
  assert.deepEqual(await service.getEnrollmentForDisplay(detail.id), detail);
  assert.deepEqual(get.mock.calls.map(call => call.arguments[0]), ['/enrollments/course']);
});

test('legacy details keep session data and fill missing fields from the matching summary', async t => {
  const get = t.mock.method(api, 'get', async (path, options) => {
    if (path === '/enrollments/course') return { id: 'course', sessions: [], totalSessions: 3 };
    return options.params.pageNumber === 1
      ? { items: [{ id: 'other' }], hasNextPage: true }
      : { items: [{ ...detail, totalSessions: 2 }], hasNextPage: false };
  });
  assert.deepEqual(await service.getEnrollmentForDisplay(detail.id), { ...detail, totalSessions: 3 });
  assert.equal(get.mock.callCount(), 3);
});

test('only session display falls back to a summary after a temporary error', async t => {
  const get = t.mock.method(api, 'get', async path => {
    if (path === '/enrollments') return { items: [detail] };
    throw new ApiError('Unavailable', { status: 503 });
  });
  await assert.rejects(service.getEnrollmentForDisplay(detail.id), { status: 503 });
  assert.equal(get.mock.callCount(), 1);
  assert.deepEqual(await service.getEnrollmentForDisplay(detail.id, { allowSummaryOnly: true }), detail);
  assert.equal(get.mock.callCount(), 3);
});

test('access and not-found errors never trigger list requests', async t => {
  for (const status of [401, 403, 404]) {
    const get = t.mock.method(api, 'get', async () => { throw new ApiError('Denied', { status }); });
    await assert.rejects(service.getEnrollmentForDisplay(detail.id, { allowSummaryOnly: true }), { status });
    assert.equal(get.mock.callCount(), 1);
    get.mock.restore();
  }
});
