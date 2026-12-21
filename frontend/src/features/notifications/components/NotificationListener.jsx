import { useEffect, useRef } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { useAuthStore } from '../../auth/store/authStore';
import { createNotificationHubConnection } from '../api/notification.service';
import { chatKeys, notificationKeys } from '../../../shared/utils/workspaceActivity';
import { shouldClearQueryCacheOnUserChange } from '../utils/notificationSession.js';
import { startHubConnection } from '../../../shared/api/signalrConnection';

let notificationHubConnected = false;
const statusListeners = new Set();

function setNotificationHubConnected(connected) {
  const next = Boolean(connected);
  if (notificationHubConnected === next) return;
  notificationHubConnected = next;
  statusListeners.forEach((listener) => listener());
}

export function subscribeNotificationHubStatus(listener) {
  statusListeners.add(listener);
  return () => statusListeners.delete(listener);
}

export function getNotificationHubConnected() {
  return notificationHubConnected;
}

export { shouldClearQueryCacheOnUserChange };

export default function NotificationListener() {
  const queryClient = useQueryClient();
  const isAuthenticated = useAuthStore((s) => s.isAuthenticated);
  const userId = useAuthStore((s) => s.user?.id ?? s.user?.userId ?? null);
  const prevUserIdRef = useRef(userId);

  useEffect(() => {
    if (shouldClearQueryCacheOnUserChange(prevUserIdRef.current, userId)) {
      queryClient.clear();
    }
    prevUserIdRef.current = userId;
  }, [userId, queryClient]);

  useEffect(() => {
    if (!isAuthenticated || !userId) {
      setNotificationHubConnected(false);
      return;
    }

    let cancelled = false;
    const abortController = new AbortController();
    const connection = createNotificationHubConnection();

    const invalidateNotifications = () => {
      queryClient.invalidateQueries({ queryKey: notificationKeys.all(userId) });
    };
    const invalidateInbox = () => {
      queryClient.invalidateQueries({ queryKey: chatKeys.unreadCount(userId) });
      queryClient.invalidateQueries({ queryKey: chatKeys.conversations(userId) });
    };

    connection.on('ReceiveNotification', invalidateNotifications);
    connection.on('InboxChanged', invalidateInbox);
    connection.onreconnecting(() => {
      if (!cancelled) setNotificationHubConnected(false);
    });
    connection.onreconnected(() => {
      if (cancelled) return;
      setNotificationHubConnected(true);
      invalidateNotifications();
      invalidateInbox();
    });
    connection.onclose(() => {
      if (!cancelled) setNotificationHubConnected(false);
    });

    startHubConnection(connection, abortController.signal)
      .then(() => {
        if (cancelled || abortController.signal.aborted) return;
        setNotificationHubConnected(true);
        invalidateNotifications();
        invalidateInbox();
      })
      .catch(() => {
        if (!cancelled) setNotificationHubConnected(false);
      });

    return () => {
      cancelled = true;
      abortController.abort();
      setNotificationHubConnected(false);
      connection.off('ReceiveNotification', invalidateNotifications);
      connection.off('InboxChanged', invalidateInbox);
      void connection.stop().catch(() => {});
    };
  }, [isAuthenticated, userId, queryClient]);

  return null;
}
