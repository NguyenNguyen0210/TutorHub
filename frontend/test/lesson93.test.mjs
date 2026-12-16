import test from 'node:test';
import assert from 'node:assert/strict';
import { isWishlistItemPending } from '../src/features/wishlist/utils/wishlistPending.js';
import { shouldClearQueryCacheOnUserChange } from '../src/features/notifications/utils/notificationSession.js';
import { syncConversationRoom } from '../src/features/conversations/hooks/useChatHub.js';

test('isWishlistItemPending scopes pending state per itemType and itemId', () => {
  const pending = [{ itemType: 'Service', itemId: 'svc-1' }];
  assert.equal(isWishlistItemPending(pending, 'Service', 'svc-1'), true);
  assert.equal(isWishlistItemPending(pending, 'Service', 'svc-2'), false);
  assert.equal(isWishlistItemPending(pending, 'Tutor', 'svc-1'), false);
  assert.equal(isWishlistItemPending([], 'Service', 'svc-1'), false);
});

test('shouldClearQueryCacheOnUserChange clears only on logout or direct account switch', () => {
  assert.equal(shouldClearQueryCacheOnUserChange(null, null), false);
  assert.equal(shouldClearQueryCacheOnUserChange(null, 'user-1'), false);
  assert.equal(shouldClearQueryCacheOnUserChange('user-1', 'user-1'), false);
  assert.equal(shouldClearQueryCacheOnUserChange('user-1', null), true);
  assert.equal(shouldClearQueryCacheOnUserChange('user-1', 'user-2'), true);
});

test('syncConversationRoom leaves previous room, joins next room, and reports failures', async () => {
  const calls = [];
  const connection = {
    invoke: async (method, roomId) => {
      calls.push([method, roomId]);
    },
  };

  const switched = await syncConversationRoom(connection, 'room-1', 'room-2');
  assert.deepEqual(calls, [
    ['LeaveConversation', 'room-1'],
    ['JoinConversation', 'room-2'],
  ]);
  assert.deepEqual(switched, { joined: true, roomId: 'room-2', degraded: false });

  const failingConnection = {
    invoke: async (method) => {
      if (method === 'JoinConversation') throw new Error('Join failed');
    },
  };
  const failed = await syncConversationRoom(failingConnection, 'room-1', 'room-2');
  assert.equal(failed.joined, false);
  assert.equal(failed.roomId, null);
  assert.equal(failed.degraded, true);
  assert.match(failed.error.message, /Join failed/);

  let stale = false;
  const staleCalls = [];
  const staleConnection = {
    invoke: async (method, roomId) => {
      staleCalls.push([method, roomId]);
      if (method === 'JoinConversation') stale = true;
    },
  };
  const staleResult = await syncConversationRoom(staleConnection, null, 'room-3', {
    isStale: () => stale,
  });
  assert.deepEqual(staleCalls, [
    ['JoinConversation', 'room-3'],
    ['LeaveConversation', 'room-3'],
  ]);
  assert.deepEqual(staleResult, { joined: false, roomId: null, degraded: false });
});
