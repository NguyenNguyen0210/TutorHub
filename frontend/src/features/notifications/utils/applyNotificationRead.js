import { notificationKeys } from '../../../shared/utils/workspaceActivity.js';

// Called only after a successful PATCH. A missing id means "mark all as read".
export async function applyNotificationRead(queryClient, userId, id) {
  const queryKey = notificationKeys.all(userId);
  await queryClient.cancelQueries({ queryKey });

  queryClient.setQueriesData({ queryKey: notificationKeys.feeds(userId) }, feed => {
    if (!feed) return feed;
    return {
      ...feed,
      pages: feed.pages.map(page => ({
        ...page,
        items: page.items.map(item => !id || item.id === id ? { ...item, isRead: true } : item),
      })),
    };
  });

  queryClient.setQueriesData({ queryKey: notificationKeys.unreadCount(userId) }, count => {
    if (typeof count !== 'number') return count;
    return id ? Math.max(0, count - 1) : 0;
  });

  // Reconcile with reads in other tabs and notifications received during the PATCH.
  void queryClient.invalidateQueries({ queryKey });
}
