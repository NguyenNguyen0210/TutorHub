import { useSyncExternalStore } from 'react';
import { useQuery } from '@tanstack/react-query';
import { useUnreadNotificationCount } from '@/features/notifications/hooks/useUnreadNotificationCount';
import chatService from '@/features/conversations/api/chat.service';
import {
  getNotificationHubConnected,
  subscribeNotificationHubStatus,
} from '@/features/notifications/components/NotificationListener';
import { chatKeys } from '@/shared/utils/workspaceActivity';

// Consumes global NotificationHub status + TanStack Query unread counters across workspace tabs/pages.
export function useWorkspaceActivity(userId, pathname) {
  const hubConnected = useSyncExternalStore(
    subscribeNotificationHubStatus,
    getNotificationHubConnected,
    () => false,
  );
  const enabled = Boolean(userId);
  const refetchInterval = hubConnected ? false : 60_000;

  // The notification page already polls the shared count every 30 seconds.
  const notificationCountQuery = useUnreadNotificationCount(userId,
    pathname === '/app/notifications' ? false : refetchInterval);

  const conversationCountQuery = useQuery({
    queryKey: chatKeys.unreadCount(userId),
    queryFn: () => chatService.getUnreadCount(),
    enabled,
    refetchInterval,
    refetchOnWindowFocus: true,
  });

  return {
    notifications: enabled ? (notificationCountQuery.data ?? 0) : 0,
    conversations: enabled ? (conversationCountQuery.data ?? 0) : 0,
  };
}
