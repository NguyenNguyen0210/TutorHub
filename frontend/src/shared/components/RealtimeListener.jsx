import { useEffect, useRef, useSyncExternalStore } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { useAuthStore } from '../../features/auth/store/authStore';
import { normalizeMessage } from '../../features/conversations/api/chat.service';
import { upsertMessageInChatCache } from '../../features/conversations/utils/chatInbox';
import { shouldClearQueryCacheOnUserChange } from '../../features/notifications/utils/notificationSession';
import { createAuthenticatedHubConnection, startHubConnection } from '../api/signalrConnection';
import { REALTIME_HUB_URL } from '../config/constants';
import { chatKeys, notificationKeys } from '../utils/workspaceActivity';

// Single global connection state for /hubs/realtime: 'connecting' | 'connected' | 'disconnected'
let realtimeStatus = 'connecting';
const statusListeners = new Set();

function setRealtimeStatus(next) {
  if (realtimeStatus === next) return;
  realtimeStatus = next;
  statusListeners.forEach((listener) => listener());
}

function subscribeRealtimeStatus(listener) {
  statusListeners.add(listener);
  return () => statusListeners.delete(listener);
}

export function getRealtimeConnected() {
  return realtimeStatus === 'connected';
}

export function useRealtimeConnected() {
  return useSyncExternalStore(
    subscribeRealtimeStatus,
    () => realtimeStatus === 'connected',
    () => false,
  );
}

export function useRealtimeDegraded() {
  return useSyncExternalStore(
    subscribeRealtimeStatus,
    () => realtimeStatus === 'disconnected',
    () => false,
  );
}

export default function RealtimeListener() {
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
      setRealtimeStatus('connecting');
      return;
    }

    let cancelled = false;
    const abortController = new AbortController();
    const connectStartedAt = Date.now();
    const connection = createAuthenticatedHubConnection(REALTIME_HUB_URL);
    setRealtimeStatus('connecting');

    const invalidateAll = () => {
      queryClient.invalidateQueries({ queryKey: notificationKeys.all(userId) });
      queryClient.invalidateQueries({ queryKey: chatKeys.unreadCount(userId) });
      queryClient.invalidateQueries({ queryKey: chatKeys.conversations(userId) });
      queryClient.invalidateQueries({ queryKey: chatKeys.allMessages(userId) });
    };

    const invalidateIfStaleBeforeConnect = (queryKey, force) => {
      if (force) {
        queryClient.invalidateQueries({ queryKey });
        return;
      }
      const queries = queryClient.getQueryCache().findAll({ queryKey });
      if (queries.some((q) => q.state.dataUpdatedAt > 0 && q.state.dataUpdatedAt < connectStartedAt)) {
        queryClient.invalidateQueries({ queryKey });
      }
    };

    const handleNotification = () => {
      if (cancelled) return;
      queryClient.invalidateQueries({ queryKey: notificationKeys.all(userId) });
    };

    const handleMessage = (rawMessage) => {
      if (cancelled) return;
      const activeUserId = useAuthStore.getState().user?.id ?? useAuthStore.getState().user?.userId ?? null;
      if (activeUserId !== userId) return;

      const message = normalizeMessage(rawMessage);
      if (!message.id || !message.conversationId) return;

      const { existed } = upsertMessageInChatCache(queryClient, userId, message);
      const isOwnEcho = existed && message.senderUserId === userId;
      if (!isOwnEcho) {
        queryClient.invalidateQueries({ queryKey: chatKeys.conversations(userId) });
        queryClient.invalidateQueries({ queryKey: chatKeys.conversation(userId, message.conversationId) });
      }
      if (message.senderUserId !== userId) {
        queryClient.invalidateQueries({ queryKey: chatKeys.unreadCount(userId) });
      }
    };

    const handleInboxChanged = (conversationId) => {
      if (cancelled) return;
      queryClient.invalidateQueries({ queryKey: chatKeys.unreadCount(userId) });
      queryClient.invalidateQueries({ queryKey: chatKeys.conversations(userId) });
      if (conversationId) {
        queryClient.invalidateQueries({ queryKey: chatKeys.conversation(userId, conversationId) });
      }
    };

    connection.on('ReceiveNotification', handleNotification);
    connection.on('ReceiveMessage', handleMessage);
    connection.on('InboxChanged', handleInboxChanged);
    connection.onreconnecting(() => {
      if (!cancelled) setRealtimeStatus('disconnected');
    });
    connection.onreconnected(() => {
      if (cancelled) return;
      setRealtimeStatus('connected');
      invalidateAll();
    });
    connection.onclose(() => {
      if (!cancelled) setRealtimeStatus('disconnected');
    });

    startHubConnection(connection, abortController.signal)
      .then((startResult) => {
        if (cancelled || abortController.signal.aborted) return;
        setRealtimeStatus('connected');
        const forceResync = Boolean(startResult?.retried);
        invalidateIfStaleBeforeConnect(notificationKeys.all(userId), forceResync);
        invalidateIfStaleBeforeConnect(chatKeys.unreadCount(userId), forceResync);
        invalidateIfStaleBeforeConnect(chatKeys.conversations(userId), forceResync);
        invalidateIfStaleBeforeConnect(chatKeys.allMessages(userId), forceResync);
      })
      .catch(() => {
        if (!cancelled) setRealtimeStatus('disconnected');
      });

    return () => {
      cancelled = true;
      abortController.abort();
      setRealtimeStatus('connecting');
      connection.off('ReceiveNotification', handleNotification);
      connection.off('ReceiveMessage', handleMessage);
      connection.off('InboxChanged', handleInboxChanged);
      void connection.stop().catch(() => {});
    };
  }, [isAuthenticated, userId, queryClient]);

  return null;
}
