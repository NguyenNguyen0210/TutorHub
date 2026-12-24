import { useQuery } from '@tanstack/react-query';
import { notificationKeys } from '@/shared/utils/workspaceActivity';
import notificationService from '../api/notification.service';

export function useUnreadNotificationCount(userId, refetchInterval = false) {
  return useQuery({
    queryKey: notificationKeys.unreadCount(userId),
    queryFn: () => notificationService.getUnreadCount(),
    enabled: Boolean(userId),
    refetchInterval,
    refetchOnWindowFocus: Boolean(refetchInterval),
  });
}
