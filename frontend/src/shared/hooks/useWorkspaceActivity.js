import { useQuery } from '@tanstack/react-query';
import { useUnreadNotificationCount } from '@/features/notifications/hooks/useUnreadNotificationCount';
import chatService from '@/features/conversations/api/chat.service';
import { useRealtimeConnected } from '@/shared/components/RealtimeListener';
import { chatKeys } from '@/shared/utils/workspaceActivity';

// Consumes global /hubs/realtime status + TanStack Query unread counters across workspace tabs/pages.
export function useWorkspaceActivity(userId) {
  const hubConnected = useRealtimeConnected();
  const enabled = Boolean(userId);
  const refetchInterval = hubConnected ? false : 60_000;

  const notificationCountQuery = useUnreadNotificationCount(userId, refetchInterval);

  const conversationCountQuery = useQuery({
    queryKey: chatKeys.unreadCount(userId),
    queryFn: () => chatService.getUnreadCount(),
    enabled,
    refetchInterval,
    refetchOnWindowFocus: !hubConnected,
  });

  return {
    notifications: enabled ? (notificationCountQuery.data ?? 0) : 0,
    conversations: enabled ? (conversationCountQuery.data ?? 0) : 0,
  };
}
