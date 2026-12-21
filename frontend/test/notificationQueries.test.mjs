import test from 'node:test';
import assert from 'node:assert/strict';
import { QueryClient } from '@tanstack/react-query';
import { notificationKeys, chatKeys } from '../src/shared/utils/workspaceActivity.js';
import { applyNotificationRead } from '../src/features/notifications/utils/applyNotificationRead.js';

test('marking read updates both feeds across pages for just the active user', async () => {
  const client = new QueryClient();
  const feed = {
    pageParams: [null, 'cursor'],
    pages: ['one', 'two'].map(id => ({ items: [{ id, isRead: false }] })),
  };
  const all = notificationKeys.feed('student', false);
  const unread = notificationKeys.feed('student', true);
  const count = notificationKeys.unreadCount('student');
  const other = notificationKeys.unreadCount('tutor');
  const chat = chatKeys.unreadCount('student');
  for (const key of [all, unread]) client.setQueryData(key, feed);
  for (const key of [count, other, chat]) client.setQueryData(key, 2);

  await applyNotificationRead(client, 'student', 'two');
  assert.equal(client.getQueryData(count), 1);
  for (const key of [all, unread]) {
    assert.deepEqual(client.getQueryData(key).pages.map(page => page.items[0].isRead), [false, true]);
    assert.deepEqual(client.getQueryData(key).pageParams, feed.pageParams);
    assert.equal(client.getQueryState(key).isInvalidated, true);
  }

  await applyNotificationRead(client, 'student');
  assert.equal(client.getQueryData(count), 0);
  assert.equal(client.getQueryData(all).pages[0].items[0].isRead, true);
  for (const key of [other, chat]) {
    assert.equal(client.getQueryData(key), 2);
    assert.equal(client.getQueryState(key).isInvalidated, false);
  }
});

test('a late read after sign-out does not recreate the previous account cache', async () => {
  const client = new QueryClient();
  client.setQueryData(notificationKeys.unreadCount('student'), 1);
  client.clear();
  await applyNotificationRead(client, 'student', 'one');
  assert.equal(client.getQueryCache().getAll().length, 0);
});
