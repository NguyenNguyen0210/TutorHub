import { useCallback, useEffect, useRef, useState } from 'react';
import { createChatHubConnection } from '../api/chat.service.js';
import { startHubConnection } from '../../../shared/api/signalrConnection.js';

const TYPING_THROTTLE_MS = 2000;

export async function syncConversationRoom(connection, previousRoomId, nextRoomId, { isStale = () => false } = {}) {
  if (!connection) {
    return { joined: false, roomId: null, degraded: false };
  }

  if (previousRoomId && previousRoomId !== nextRoomId) {
    await connection.invoke('LeaveConversation', previousRoomId).catch(() => {});
  }

  if (!nextRoomId || isStale()) {
    return { joined: false, roomId: null, degraded: false };
  }

  try {
    await connection.invoke('JoinConversation', nextRoomId);
    if (isStale()) {
      await connection.invoke('LeaveConversation', nextRoomId).catch(() => {});
      return { joined: false, roomId: null, degraded: false };
    }
    return { joined: true, roomId: nextRoomId, degraded: false };
  } catch (error) {
    if (isStale()) {
      return { joined: false, roomId: null, degraded: false };
    }
    return { joined: false, roomId: null, degraded: true, error };
  }
}

// Keeps one SignalR ChatHub connection for the Messages page lifetime and switches rooms via Leave/Join.
export function useChatHub({ enabled, activeConversationId, currentUserId, onMessage, onTyping, onRoomSynced }) {
  const [hubReady, setHubReady] = useState(false);
  const [realtimeDegraded, setRealtimeDegraded] = useState(false);

  const hubRef = useRef(null);
  const joinedRoomRef = useRef(null);
  const activeConversationIdRef = useRef(activeConversationId);
  const lastTypingAtRef = useRef(0);
  const onMessageRef = useRef(onMessage);
  const onTypingRef = useRef(onTyping);
  const onRoomSyncedRef = useRef(onRoomSynced);

  useEffect(() => {
    activeConversationIdRef.current = activeConversationId;
  }, [activeConversationId]);

  useEffect(() => {
    onMessageRef.current = onMessage;
    onTypingRef.current = onTyping;
    onRoomSyncedRef.current = onRoomSynced;
  }, [onMessage, onTyping, onRoomSynced]);

  useEffect(() => {
    lastTypingAtRef.current = 0;
  }, [activeConversationId]);

  useEffect(() => {
    if (!enabled || !currentUserId) {
      setHubReady(false);
      setRealtimeDegraded(false);
      joinedRoomRef.current = null;
      return undefined;
    }

    let cancelled = false;
    const controller = new AbortController();
    const connection = createChatHubConnection();
    hubRef.current = connection;
    joinedRoomRef.current = null;

    const handleMessage = (message) => {
      if (cancelled || message?.conversationId !== activeConversationIdRef.current) return;
      onMessageRef.current?.(message);
    };

    const handleTyping = (convId, senderId) => {
      if (cancelled || convId !== activeConversationIdRef.current || senderId === currentUserId) return;
      onTypingRef.current?.(convId, senderId);
    };

    connection.on('ReceiveMessage', handleMessage);
    connection.on('UserTyping', handleTyping);
    connection.onreconnecting(() => {
      if (cancelled) return;
      setHubReady(false);
      setRealtimeDegraded(true);
    });
    connection.onreconnected(() => {
      if (cancelled) return;
      setHubReady(true);
      const roomId = activeConversationIdRef.current;
      void syncConversationRoom(connection, null, roomId, {
        isStale: () => cancelled || activeConversationIdRef.current !== roomId,
      }).then((result) => {
        if (cancelled) return;
        if (result.joined) {
          joinedRoomRef.current = result.roomId;
          setRealtimeDegraded(false);
          onRoomSyncedRef.current?.(result.roomId);
        } else if (result.degraded) {
          joinedRoomRef.current = null;
          setRealtimeDegraded(true);
        }
      });
    });
    connection.onclose(() => {
      if (cancelled) return;
      joinedRoomRef.current = null;
      setHubReady(false);
      setRealtimeDegraded(true);
    });

    startHubConnection(connection, controller.signal)
      .then(() => {
        if (cancelled || controller.signal.aborted) return;
        setHubReady(true);
        setRealtimeDegraded(false);
      })
      .catch(() => {
        if (cancelled) return;
        setHubReady(false);
        setRealtimeDegraded(true);
      });

    return () => {
      cancelled = true;
      controller.abort();
      joinedRoomRef.current = null;
      setHubReady(false);
      if (hubRef.current === connection) hubRef.current = null;
      connection.off('ReceiveMessage', handleMessage);
      connection.off('UserTyping', handleTyping);
      void connection.stop().catch(() => {});
    };
  }, [enabled, currentUserId]);

  useEffect(() => {
    const connection = hubRef.current;
    if (!hubReady || !connection) return undefined;

    let cancelled = false;
    const previousRoomId = joinedRoomRef.current;
    const targetRoomId = activeConversationId || null;

    void syncConversationRoom(connection, previousRoomId, targetRoomId, {
      isStale: () => cancelled || activeConversationIdRef.current !== targetRoomId,
    }).then((result) => {
      if (cancelled) return;
      if (result.joined) {
        joinedRoomRef.current = result.roomId;
        setRealtimeDegraded(false);
        onRoomSyncedRef.current?.(result.roomId);
      } else if (result.degraded) {
        joinedRoomRef.current = null;
        setRealtimeDegraded(true);
      } else if (!targetRoomId) {
        joinedRoomRef.current = null;
      }
    });

    return () => {
      cancelled = true;
    };
  }, [hubReady, activeConversationId]);

  const sendTyping = useCallback((conversationId) => {
    const connection = hubRef.current;
    if (!conversationId || connection?.state !== 'Connected') return;
    const now = Date.now();
    if (now - lastTypingAtRef.current < TYPING_THROTTLE_MS) return;
    lastTypingAtRef.current = now;
    connection.invoke('SendTyping', conversationId).catch(() => {});
  }, []);

  return {
    realtimeDegraded,
    sendTyping,
  };
}
