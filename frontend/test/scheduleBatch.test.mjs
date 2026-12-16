import test from 'node:test';
import assert from 'node:assert/strict';
import { sessionService } from '../src/features/sessions/api/session.service.js';
import { api } from '../src/shared/api/api.js';

test('empty and oversized batches never reach the API', async t => {
  const post = t.mock.method(api, 'post', async () => []);
  await assert.rejects(sessionService.scheduleSessionsBatch(Array.from({ length: 51 })), /50/);
  await assert.rejects(sessionService.scheduleSessionsBatch([]), /ít nhất/);
  assert.equal(post.mock.callCount(), 0);
});

test('each valid selection is sent as one atomic request', async t => {
  const post = t.mock.method(api, 'post', async () => []);
  for (const size of [1, 49, 50]) {
    const items = Array.from({ length: size }, (_, sessionId) => ({ sessionId }));
    await sessionService.scheduleSessionsBatch(items);
    assert.deepEqual(post.mock.calls.at(-1).arguments.slice(0, 2), ['/sessions/schedule-batch', { items }]);
  }
  assert.equal(post.mock.callCount(), 3);
});
