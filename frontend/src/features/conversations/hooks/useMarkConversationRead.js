import { useCallback, useEffect, useMemo, useRef } from 'react';
import { useAuthStore } from '@/features/auth/store/authStore';
import chatService from '@/features/conversations/api/chat.service';
import {
  getOldestLoadedMessage,
  getReadCutoffMessage,
  hasUnreadIncomingMessages,
  markMessagesReadInCache,
  mergeAckedReadRange,
  shouldSendReadReceipt,
} from '@/features/conversations/utils/chatInbox';
import { getRealtimeConnected } from '@/shared/components/RealtimeListener';
import { chatKeys } from '@/shared/utils/workspaceActivity';

// Tracks acknowledged read bounds per room and sends PUT /read only for visible, viewed messages.
export function useMarkConversationRead({
  queryClient,
  currentUserId,
  activeConversationId,
  activeConv,
  messages,
  isMessagesReady,
  hasOlderPages,
}) {
  const ackedRangeByRoomRef = useRef(new Map());
  const inFlightCutoffByRoomRef = useRef(new Map());
  const latestReadStateRef = useRef({});

  useEffect(() => {
    ackedRangeByRoomRef.current.clear();
    inFlightCutoffByRoomRef.current.clear();
  }, [currentUserId]);

  const readCutoff = useMemo(
    () => getReadCutoffMessage(messages, activeConversationId, currentUserId),
    [messages, activeConversationId, currentUserId],
  );
  const oldestLoadedMessage = useMemo(
    () => getOldestLoadedMessage(messages, activeConversationId),
    [messages, activeConversationId],
  );
  // When older pages are still unloaded, bound mark-as-read to the viewed window so unseen older messages stay unread.
  const readLowerBound = hasOlderPages ? oldestLoadedMessage : null;
  const hasUnreadInRoom = useMemo(
    () => (
      hasOlderPages
        ? hasUnreadIncomingMessages(messages, activeConversationId, currentUserId)
        : (hasUnreadIncomingMessages(messages, activeConversationId, currentUserId) || (activeConv?.unreadCount ?? 0) > 0)
    ),
    [messages, activeConversationId, currentUserId, hasOlderPages, activeConv?.unreadCount],
  );

  const hasActiveConversation = Boolean(activeConv);

  useEffect(() => {
    latestReadStateRef.current = {
      ownerId: currentUserId,
      roomId: activeConversationId,
      hasActiveConversation,
      isMessagesReady,
      cutoff: readCutoff,
      lowerBound: readLowerBound,
      hasUnread: hasUnreadInRoom,
    };
  }, [currentUserId, activeConversationId, hasActiveConversation, isMessagesReady, readCutoff, readLowerBound, hasUnreadInRoom]);

  const tryMarkRead = useCallback(() => {
    const state = latestReadStateRef.current;
    if (!state.ownerId || !state.roomId || !state.hasActiveConversation || !state.isMessagesReady) return;

    const { ownerId, roomId, cutoff, lowerBound, hasUnread } = state;
    if (!shouldSendReadReceipt({
      isDocumentHidden: document.hidden,
      conversationId: roomId,
      cutoff,
      lowerBound,
      hasUnread,
      ackedRange: ackedRangeByRoomRef.current.get(roomId),
      inFlightCutoff: inFlightCutoffByRoomRef.current.get(roomId),
    })) {
      return;
    }

    inFlightCutoffByRoomRef.current.set(roomId, cutoff);
    chatService.markConversationAsRead(roomId, cutoff.id, lowerBound?.id || null)
      .then(() => {
        if (inFlightCutoffByRoomRef.current.get(roomId)?.id === cutoff.id) {
          inFlightCutoffByRoomRef.current.delete(roomId);
        }
        const latestUserId = useAuthStore.getState().user?.id || useAuthStore.getState().user?.userId;
        if (latestUserId !== ownerId) return;

        const nextRange = mergeAckedReadRange(ackedRangeByRoomRef.current.get(roomId), { from: lowerBound, to: cutoff });
        ackedRangeByRoomRef.current.set(roomId, nextRange);

        markMessagesReadInCache(queryClient, {
          userId: ownerId,
          conversationId: roomId,
          cutoff,
          lowerBound,
        });

        if (!getRealtimeConnected()) {
          queryClient.invalidateQueries({ queryKey: chatKeys.unreadCount(ownerId) });
          queryClient.invalidateQueries({ queryKey: chatKeys.conversations(ownerId) });
          queryClient.invalidateQueries({ queryKey: chatKeys.conversation(ownerId, roomId) });
        }

        // If newer messages arrived or older unread pages loaded while this PUT was in flight, mark them next.
        const latest = latestReadStateRef.current;
        if (latest.ownerId === ownerId && latest.roomId === roomId) {
          tryMarkRead();
        }
      })
      .catch(() => {
        if (inFlightCutoffByRoomRef.current.get(roomId)?.id === cutoff.id) {
          inFlightCutoffByRoomRef.current.delete(roomId);
        }
      });
  }, [queryClient]);

  useEffect(() => {
    if (!activeConversationId || !hasActiveConversation || !isMessagesReady) return undefined;
    tryMarkRead();
    window.addEventListener('focus', tryMarkRead);
    document.addEventListener('visibilitychange', tryMarkRead);
    return () => {
      window.removeEventListener('focus', tryMarkRead);
      document.removeEventListener('visibilitychange', tryMarkRead);
    };
  }, [
    activeConversationId,
    hasActiveConversation,
    isMessagesReady,
    readCutoff?.id,
    readLowerBound?.id,
    hasOlderPages,
    hasUnreadInRoom,
    tryMarkRead,
  ]);
}
