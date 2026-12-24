import test, { describe } from 'node:test';
import assert from 'node:assert/strict';
import { notificationDestination, notificationKeys, chatKeys } from '../src/shared/utils/workspaceActivity.js';
import { QueryClient } from '@tanstack/react-query';
import { applyNotificationRead } from '../src/features/notifications/utils/applyNotificationRead.js';
import { shouldClearQueryCacheOnUserChange } from '../src/features/notifications/utils/notificationSession.js';

describe('notificationDestination', () => {
  // Keep previously stored links usable as well as the current notification URLs.
  test('legacy deep links resolve to real routes for the matching role', () => {
    const id = '11111111-1111-1111-1111-111111111111';

    assert.equal(notificationDestination(`/enrollments/${id}`, 'Tutor'), `/tutor/enrollments/${id}`);
    assert.equal(notificationDestination(`/enrollments/${id}`, 'Student'), `/student/enrollments/${id}`);
    assert.equal(notificationDestination(`/sessions/${id}`, 'Tutor'), `/tutor/sessions/${id}`);
    assert.equal(notificationDestination(`/sessions/${id}`, 'Student'), `/student/sessions/${id}`);
    assert.equal(notificationDestination(`/conversations/${id}`, 'Student'), `/app/messages?conversationId=${id}`);
    assert.equal(notificationDestination(`/admin/disputes/${id}`, 'Admin'), `/admin/disputes/${id}`);
    assert.equal(notificationDestination(`/admin/disputes/${id}`, 'Student'), `/app/disputes/${id}`);
    assert.equal(notificationDestination(`/admin/tutor-applications/${id}`, 'Admin'), `/admin/tutor-applications?applicationId=${id}`);
    assert.equal(notificationDestination(`/admin/withdrawals/${id}`, 'Admin'), `/admin/withdrawals?withdrawalId=${id}`);
    assert.equal(notificationDestination(`/admin/reports/${id}`, 'Admin'), `/admin/trust-reports/${id}`);
    assert.equal(notificationDestination(`/admin/trust-reports/${id}`, 'Admin'), `/admin/trust-reports/${id}`);
    assert.equal(notificationDestination('/wallet/withdrawals', 'Tutor'), '/tutor/wallet?tab=withdrawals');
  });

  test('admin top-up review opens the wallet console on the matching record', () => {
    const id = '22222222-2222-2222-2222-222222222222';
    const link = `/admin/student-wallets?tab=topups&recordId=${id}`;
    assert.equal(notificationDestination(link, 'Admin'), link);
    // Non-admins must never be sent into the admin console.
    assert.equal(notificationDestination(link, 'Student'), null);
  });

  test('retired or unknown destinations are dropped instead of producing a 404', () => {
    assert.equal(notificationDestination('/admin/student-topups', 'Admin'), null);
    assert.equal(notificationDestination('/tutor/reviews', 'Tutor'), null);
    assert.equal(notificationDestination('/wallet/transactions/abc', 'Tutor'), null);
    assert.equal(notificationDestination('/admin/anything', 'Admin'), null);
  });

  test('only same-site absolute paths are accepted', () => {
    assert.equal(notificationDestination('https://evil.example/enrollments/1', 'Tutor'), null);
    assert.equal(notificationDestination('//evil.example/enrollments/1', 'Tutor'), null);
    assert.equal(notificationDestination('/enrollments/1\r\nSet-Cookie: x', 'Tutor'), null);
    assert.equal(notificationDestination('enrollments/1', 'Tutor'), null);
    assert.equal(notificationDestination('', 'Tutor'), null);
    assert.equal(notificationDestination(null, 'Tutor'), null);
  });
});

describe('notificationQueries', () => {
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

  test('shouldClearQueryCacheOnUserChange clears only on logout or direct account switch', () => {
    assert.equal(shouldClearQueryCacheOnUserChange(null, null), false);
    assert.equal(shouldClearQueryCacheOnUserChange(null, 'user-1'), false);
    assert.equal(shouldClearQueryCacheOnUserChange('user-1', 'user-1'), false);
    assert.equal(shouldClearQueryCacheOnUserChange('user-1', null), true);
    assert.equal(shouldClearQueryCacheOnUserChange('user-1', 'user-2'), true);
  });
});
