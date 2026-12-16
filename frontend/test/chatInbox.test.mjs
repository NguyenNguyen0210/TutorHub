import test from 'node:test';
import assert from 'node:assert/strict';
import {
  compareMessageOrder,
  sortMessages,
  isNewerMessageForConversation,
} from '../src/features/conversations/utils/chatInbox.js';

test('sortMessages deduplicates by id and breaks same-timestamp ties deterministically by id', () => {
  const m2 = { id: '00000000-0000-0000-0000-000000000002', createdAt: '2026-12-15T10:00:00Z', content: 'Second' };
  const m1 = { id: '00000000-0000-0000-0000-000000000001', createdAt: '2026-12-15T10:00:00Z', content: 'First' };
  const m1Dup = { ...m1, content: 'First' };

  const sorted = sortMessages([m2, m1, m1Dup]);
  assert.equal(sorted.length, 2);
  assert.equal(sorted[0].id, m1.id);
  assert.equal(sorted[1].id, m2.id);
});

test('isNewerMessageForConversation prevents older or lower-id same-timestamp message from overwriting preview', () => {
  const conv = {
    id: 'conv-1',
    lastMessageId: '00000000-0000-0000-0000-000000000002',
    lastMessageAt: '2026-12-15T10:00:00Z',
  };

  // Same timestamp, lower id -> must NOT overwrite preview (M2 stays latest)
  assert.equal(
    isNewerMessageForConversation(conv, {
      id: '00000000-0000-0000-0000-000000000001',
      createdAt: '2026-12-15T10:00:00Z',
    }),
    false
  );

  // Same timestamp, higher id -> newer
  assert.equal(
    isNewerMessageForConversation(conv, {
      id: '00000000-0000-0000-0000-000000000003',
      createdAt: '2026-12-15T10:00:00Z',
    }),
    true
  );

  // Earlier timestamp -> false
  assert.equal(
    isNewerMessageForConversation(conv, {
      id: '00000000-0000-0000-0000-000000000009',
      createdAt: '2026-12-15T09:59:59Z',
    }),
    false
  );

  // Empty conversation without lastMessageAt -> true
  assert.equal(
    isNewerMessageForConversation({ id: 'conv-2', lastMessageAt: null }, { id: 'msg-1', createdAt: '2026-12-15T10:00:00Z' }),
    true
  );
});

test('compareMessageOrder handles Z vs +00:00 equivalent timestamps consistently', () => {
  const a = { id: 'a', createdAt: '2026-12-15T10:00:00Z' };
  const b = { id: 'b', createdAt: '2026-12-15T10:00:00.000+00:00' };
  assert.ok(compareMessageOrder(a, b) < 0);
});
