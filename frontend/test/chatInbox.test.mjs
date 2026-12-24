import test from 'node:test';
import assert from 'node:assert/strict';
import { QueryClient } from '@tanstack/react-query';
import {
  compareMessageOrder,
  getOldestLoadedMessage,
  getOrCreateDraftIdempotencyKey,
  getReadCutoffMessage,
  hasUnreadIncomingMessages,
  markMessagesReadInCache,
  mergeAckedReadRange,
  shouldKeepSendIdempotencyKey,
  shouldSendReadReceipt,
  sortMessages,
  upsertMessageInChatCache,
  upsertMessageInInfinitePages,
} from '../src/features/conversations/utils/chatInbox.js';
import { chatKeys } from '../src/shared/utils/workspaceActivity.js';

test('sortMessages deduplicates by id and breaks same-timestamp ties deterministically by id', () => {
  const m2 = { id: '00000000-0000-0000-0000-000000000002', createdAt: '2026-12-15T10:00:00Z', content: 'Second' };
  const m1 = { id: '00000000-0000-0000-0000-000000000001', createdAt: '2026-12-15T10:00:00Z', content: 'First' };
  const m1Dup = { ...m1, content: 'First' };

  const sorted = sortMessages([m2, m1, m1Dup]);
  assert.equal(sorted.length, 2);
  assert.equal(sorted[0].id, m1.id);
  assert.equal(sorted[1].id, m2.id);
});

test('compareMessageOrder handles Z vs +00:00 and sub-millisecond timestamps before UUID tie-breaker', () => {
  const a = { id: 'a', createdAt: '2026-12-15T10:00:00Z' };
  const b = { id: 'b', createdAt: '2026-12-15T10:00:00.000+00:00' };
  assert.ok(compareMessageOrder(a, b) < 0);

  const earlierHighId = {
    id: 'ffffffff-ffff-ffff-ffff-fffffffffff1',
    createdAt: '2026-12-15T10:00:00.123456Z',
  };
  const laterLowId = {
    id: '00000000-0000-0000-0000-000000000001',
    createdAt: '2026-12-15T10:00:00.123789Z',
  };
  assert.ok(compareMessageOrder(earlierHighId, laterLowId) < 0);
  assert.deepEqual(sortMessages([laterLowId, earlierHighId]).map(m => m.id), [earlierHighId.id, laterLowId.id]);
});

test('sortMessages preserves isRead and readAt when a stale unread duplicate arrives later', () => {
  const readMsg = {
    id: '00000000-0000-0000-0000-000000000010',
    createdAt: '2026-12-15T10:00:00Z',
    isRead: true,
    readAt: '2026-12-15T10:01:00Z',
    content: 'Hello',
  };
  const staleUnread = { ...readMsg, isRead: false, readAt: null };
  const sorted = sortMessages([readMsg, staleUnread]);
  assert.equal(sorted.length, 1);
  assert.equal(sorted[0].isRead, true);
  assert.equal(sorted[0].readAt, '2026-12-15T10:01:00Z');
});

test('getReadCutoffMessage and shouldSendReadReceipt skip empty, wrong-room, own-only, hidden, duplicate, and allow retry after failure', () => {
  const roomA = 'conv-a';
  const roomB = 'conv-b';
  const student = 'student-1';
  const tutor = 'tutor-1';

  assert.equal(getReadCutoffMessage([], roomA, student), null);

  const ownOnly = [{ id: 'm-own', conversationId: roomA, senderUserId: student, createdAt: '2026-12-15T10:00:00Z', isRead: false }];
  assert.equal(getReadCutoffMessage(ownOnly, roomA, student), null);

  const wrongRoom = [{ id: 'm-other', conversationId: roomB, senderUserId: tutor, createdAt: '2026-12-15T10:00:00Z', isRead: false }];
  assert.equal(getReadCutoffMessage(wrongRoom, roomA, student), null);

  const mixed = sortMessages([
    ...wrongRoom,
    { id: '00000000-0000-0000-0000-000000000001', conversationId: roomA, senderUserId: tutor, createdAt: '2026-12-15T10:00:00.100100Z', isRead: false },
    { id: '00000000-0000-0000-0000-000000000002', conversationId: roomA, senderUserId: tutor, createdAt: '2026-12-15T10:00:00.100500Z', isRead: false },
    { id: '00000000-0000-0000-0000-000000000009', conversationId: roomA, senderUserId: student, createdAt: '2026-12-15T10:00:05Z', isRead: false },
  ]);
  const cutoff = getReadCutoffMessage(mixed, roomA, student);
  assert.equal(cutoff.id, '00000000-0000-0000-0000-000000000002');
  assert.equal(hasUnreadIncomingMessages(mixed, roomA, student), true);

  assert.equal(shouldSendReadReceipt({ isDocumentHidden: true, conversationId: roomA, cutoff, hasUnread: true }), false);
  assert.equal(shouldSendReadReceipt({ isDocumentHidden: false, conversationId: roomA, cutoff, hasUnread: true }), true);
  assert.equal(shouldSendReadReceipt({ isDocumentHidden: false, conversationId: roomA, cutoff, hasUnread: true, ackedRange: { from: null, to: cutoff } }), false);
  assert.equal(shouldSendReadReceipt({ isDocumentHidden: false, conversationId: roomA, cutoff, hasUnread: true, inFlightCutoff: cutoff }), false);
  assert.equal(shouldSendReadReceipt({ isDocumentHidden: false, conversationId: roomA, cutoff, hasUnread: true, ackedRange: null, inFlightCutoff: null }), true);
});

test('upsertMessageInChatCache deduplicates HTTP and SignalR in both arrival orders, preserves pages/pageParams, read state, and out-of-order sorting', () => {
  const client = new QueryClient();
  const student = 'student-1';
  const tutor = 'tutor-1';
  const convId = 'conv-1';

  client.setQueryData(chatKeys.messages(student, convId), {
    pageParams: [null, 'cursor-page-2'],
    pages: [
      { items: [], nextCursor: 'cursor-page-2', hasMore: true },
      { items: [{ id: 'm-old', conversationId: convId, senderUserId: tutor, createdAt: '2026-12-15T09:00:00Z', content: 'Old', isRead: true, readAt: '2026-12-15T09:01:00Z' }], nextCursor: null, hasMore: false },
    ],
  });

  // Order A: HTTP response first, then SignalR ReceiveMessage for first message in room
  const m1 = { id: 'm-1', conversationId: convId, senderUserId: student, createdAt: '2026-12-15T10:00:00Z', content: 'Xin chao', isRead: false, readAt: null };
  assert.deepEqual(upsertMessageInChatCache(client, student, m1), { existed: false });
  assert.deepEqual(upsertMessageInChatCache(client, student, m1), { existed: true });

  // Order B: Newer message arrives before slightly older message -> thread stays sorted ascending
  const m3 = { id: 'm-3', conversationId: convId, senderUserId: student, createdAt: '2026-12-15T10:00:05Z', content: 'Tin moi', isRead: false, readAt: null };
  const m2 = { id: 'm-2', conversationId: convId, senderUserId: tutor, createdAt: '2026-12-15T10:00:02Z', content: 'Tin den cham', isRead: false, readAt: null };
  assert.deepEqual(upsertMessageInChatCache(client, student, m3), { existed: false });
  assert.deepEqual(upsertMessageInChatCache(client, student, m2), { existed: false });
  assert.deepEqual(upsertMessageInChatCache(client, student, m2), { existed: true });

  const cachedPages = client.getQueryData(chatKeys.messages(student, convId));
  assert.deepEqual(cachedPages.pageParams, [null, 'cursor-page-2']);
  assert.equal(cachedPages.pages.length, 2);
  assert.deepEqual(cachedPages.pages[0].items.map(m => m.id), ['m-1', 'm-2', 'm-3']);

  // Cross-page duplicate updates in place on page 2 without duplicating into page 1 or clearing isRead
  const { next, existed } = upsertMessageInInfinitePages(cachedPages, {
    id: 'm-old', conversationId: convId, senderUserId: tutor, createdAt: '2026-12-15T09:00:00Z', content: 'Old', isRead: false, readAt: null,
  });
  assert.equal(existed, true);
  assert.equal(next.pages[0].items.some(m => m.id === 'm-old'), false);
  assert.equal(next.pages[1].items.find(m => m.id === 'm-old').isRead, true);
  assert.equal(next.pages[1].items.find(m => m.id === 'm-old').readAt, '2026-12-15T09:01:00Z');
});

test('markMessagesReadInCache respects both cutoff and lowerBound for >50 unread messages and concurrent arrivals', () => {
  const client = new QueryClient();
  const student = 'student-1';
  const tutor = 'tutor-1';
  const convId = 'conv-60';

  const makeMsg = (n) => ({
    id: `00000000-0000-0000-0000-${String(n).padStart(12, '0')}`,
    conversationId: convId,
    senderUserId: tutor,
    createdAt: `2026-12-15T10:${String(Math.floor(n / 60)).padStart(2, '0')}:${String(n % 60).padStart(2, '0')}Z`,
    content: `Msg ${n}`,
    isRead: false,
    readAt: null,
  });

  const page1Items = Array.from({ length: 50 }, (_, idx) => makeMsg(idx + 11)); // #11..#60
  const page2Items = Array.from({ length: 10 }, (_, idx) => makeMsg(idx + 1));  // #1..#10
  const newerArrival = makeMsg(61);

  client.setQueryData(chatKeys.messages(student, convId), {
    pageParams: [null],
    pages: [{ items: [...page1Items, newerArrival], nextCursor: 'p2', hasMore: true }],
  });

  const sortedPage1 = sortMessages(page1Items);
  const oldest1 = getOldestLoadedMessage(sortedPage1, convId);
  const cutoff1 = getReadCutoffMessage(sortedPage1, convId, student);
  assert.equal(oldest1.id, page1Items[0].id);
  assert.equal(cutoff1.id, page1Items[49].id);

  // Page 1 PUT marks only [#11..#60]; #61 (arrived while PUT was in flight) stays unread.
  let acked = mergeAckedReadRange(null, { from: oldest1, to: cutoff1 });
  markMessagesReadInCache(client, { userId: student, conversationId: convId, cutoff: cutoff1, lowerBound: oldest1 });
  const afterPage1 = client.getQueryData(chatKeys.messages(student, convId)).pages[0].items;
  assert.equal(afterPage1.filter(m => m.isRead).length, 50);
  assert.equal(afterPage1.find(m => m.id === newerArrival.id).isRead, false);

  // Focus/visibility on same page 1 window must NOT re-send PUT for same cutoff.
  assert.equal(shouldSendReadReceipt({
    isDocumentHidden: false, conversationId: convId, cutoff: cutoff1, lowerBound: oldest1, hasUnread: true, ackedRange: acked,
  }), false);

  // Loading page 2 (#1..#10, hasNextPage=false) expands window below oldest1 -> MUST allow PUT!
  client.setQueryData(chatKeys.messages(student, convId), prev => ({
    pageParams: [null, 'p2'],
    pages: [...prev.pages, { items: page2Items, nextCursor: null, hasMore: false }],
  }));
  assert.equal(shouldSendReadReceipt({
    isDocumentHidden: false, conversationId: convId, cutoff: newerArrival, lowerBound: null, hasUnread: true, ackedRange: acked,
  }), true);

  acked = mergeAckedReadRange(acked, { from: null, to: newerArrival });
  markMessagesReadInCache(client, { userId: student, conversationId: convId, cutoff: newerArrival, lowerBound: null });
  const allLoaded = client.getQueryData(chatKeys.messages(student, convId)).pages.flatMap(p => p.items);
  assert.equal(allLoaded.every(m => m.isRead), true);
  assert.equal(shouldSendReadReceipt({
    isDocumentHidden: false, conversationId: convId, cutoff: newerArrival, lowerBound: null, hasUnread: true, ackedRange: acked,
  }), false);
});

test('send message idempotency key stays stable for retries after ambiguous failures and rotates on draft edit or definitive error', () => {
  const store = new Map();

  const key1 = getOrCreateDraftIdempotencyKey(store, { ownerId: 'u1', conversationId: 'c1', content: 'Hello' });
  assert.match(key1, /^msg-/);

  const retryKey = getOrCreateDraftIdempotencyKey(store, { ownerId: 'u1', conversationId: 'c1', content: 'Hello' });
  assert.equal(retryKey, key1);

  const editedTextKey = getOrCreateDraftIdempotencyKey(store, { ownerId: 'u1', conversationId: 'c1', content: 'Hello!' });
  assert.notEqual(editedTextKey, key1);

  assert.equal(shouldKeepSendIdempotencyKey({ status: 0 }), true);
  assert.equal(shouldKeepSendIdempotencyKey({ status: 504 }), true);
  assert.equal(shouldKeepSendIdempotencyKey({ status: 409, code: 'IDEMPOTENCY_PROCESSING' }), true);
  assert.equal(shouldKeepSendIdempotencyKey({ status: 409, code: 'IDEMPOTENCY_FAILED' }), false);
  assert.equal(shouldKeepSendIdempotencyKey({ status: 400 }), false);
  assert.equal(shouldKeepSendIdempotencyKey({ status: 403 }), false);
  assert.equal(shouldKeepSendIdempotencyKey({ status: 500 }), false);
});
