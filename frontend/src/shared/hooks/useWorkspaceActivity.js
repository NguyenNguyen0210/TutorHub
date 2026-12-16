import { useEffect, useSyncExternalStore } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import notificationService from '@/features/notifications/api/notification.service';
import chatService from '@/features/conversations/api/chat.service';
import {
  getNotificationHubConnected,
  subscribeNotificationHubStatus,
} from '@/features/notifications/components/NotificationListener';
import { WORKSPACE_ACTIVITY_CHANGED } from '@/shared/utils/workspaceActivity';

// Consumes global NotificationHub status + TanStack Query unread counters across workspace tabs/pages.
export function useWorkspaceActivity(userId, _pathname) {
  const queryClient = useQueryClient();
  const hubConnected = useSyncExternalStore(
    subscribeNotificationHubStatus,
    getNotificationHubConnected,
    () => false,
  );
  const enabled = Boolean(userId);
  const refetchInterval = hubConnected ? false : 60_000;

  const notificationCountQuery = useQuery({
    queryKey: ['notifications', 'unread-count', userId],
    queryFn: () => notificationService.getUnreadCount(),
    enabled,
    refetchInterval,
    refetchOnWindowFocus: true,
  });

  const conversationCountQuery = useQuery({
    queryKey: ['chat', 'unread-count', userId],
    queryFn: () => chatService.getUnreadCount(),
    enabled,
    refetchInterval,
    refetchOnWindowFocus: true,
  });

  useEffect(() => {
    if (!userId) return undefined;

    const onActivityChanged = (event) => {
      const explicitCount = event.detail?.unreadNotifications;
      if (event.detail?.userId === userId && Number.isInteger(explicitCount) && explicitCount >= 0) {
        queryClient.setQueryData(['notifications', 'unread-count', userId], explicitCount);
      } else {
        queryClient.invalidateQueries({ queryKey: ['notifications', 'unread-count', userId] });
      }
      queryClient.invalidateQueries({ queryKey: ['chat', 'unread-count', userId] });
    };

    window.addEventListener(WORKSPACE_ACTIVITY_CHANGED, onActivityChanged);
    return () => {
      window.removeEventListener(WORKSPACE_ACTIVITY_CHANGED, onActivityChanged);
    };
  }, [userId, queryClient]);

  return {
    notifications: enabled ? (notificationCountQuery.data ?? 0) : 0,
    conversations: enabled ? (conversationCountQuery.data ?? 0) : 0,
  };
}
