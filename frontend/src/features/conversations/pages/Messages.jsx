import { useState, useEffect, useRef, useMemo, useLayoutEffect, useCallback } from 'react';
import { Link, useSearchParams } from 'react-router-dom';
import { useQuery, useInfiniteQuery, useMutation, useQueryClient } from '@tanstack/react-query';
import { cn } from '@/shared/lib/cn';
import { userFacingError } from '@/shared/utils/userFacingError';
import chatService from '@/features/conversations/api/chat.service';
import { useMarkConversationRead } from '@/features/conversations/hooks/useMarkConversationRead';
import {
  getOrCreateDraftIdempotencyKey,
  includeActiveConversation,
  shouldKeepSendIdempotencyKey,
  sortMessages,
  upsertMessageInChatCache,
} from '@/features/conversations/utils/chatInbox';
import ConversationSidebar from '@/features/conversations/components/ConversationSidebar';
import MessageThread, { MessageSkeleton } from '@/features/conversations/components/MessageThread';
import MessageComposer from '@/features/conversations/components/MessageComposer';
import { useRealtimeConnected, useRealtimeDegraded } from '@/shared/components/RealtimeListener';
import { useMyEnrollments } from '@/features/enrollments/hooks/useMyEnrollments';
import tutorService from '@/features/tutors/api/tutor.service';
import { useAuthStore } from '@/features/auth/store/authStore';
import { chatKeys } from '@/shared/utils/workspaceActivity';
import Card from '@/shared/components/ui/Card';
import Button from '@/shared/components/ui/Button';
import Icon from '@/shared/components/ui/Icon';

const INBOX_PAGE_SIZE = 20;
const SEARCH_DEBOUNCE_MS = 250;

export default function Messages() {
  const [searchParams, setSearchParams] = useSearchParams();
  const activeConversationId = searchParams.get('conversationId');
  const { user } = useAuthStore();
  const currentUserId = user?.id || user?.userId;
  const isStudent = user?.role === 'Student';
  const dashboardPath = user?.role === 'Tutor'
    ? '/tutor/dashboard'
    : user?.role === 'Admin'
      ? '/admin/dashboard'
      : '/student/dashboard';

  const queryClient = useQueryClient();
  const realtimeConnected = useRealtimeConnected();
  const realtimeDegraded = useRealtimeDegraded();
  const [search, setSearch] = useState('');
  const [debouncedSearch, setDebouncedSearch] = useState('');
  const [unreadOnly, setUnreadOnly] = useState(false);
  const [drafts, setDrafts] = useState({});
  const [sendErrors, setSendErrors] = useState({});
  const [contactError, setContactError] = useState(null);

  const scrollToBottomRef = useRef(true);
  const currentConversationRef = useRef(activeConversationId);
  const sendIdempotencyKeysRef = useRef(new Map());
  const sendingRef = useRef(false);
  const triggeredContactRef = useRef(null);

  const inboxFilters = useMemo(
    () => ({ search: debouncedSearch, unreadOnly }),
    [debouncedSearch, unreadOnly],
  );
  const conversationKey = useMemo(
    () => chatKeys.conversationsList(currentUserId, inboxFilters),
    [currentUserId, inboxFilters],
  );
  const messageKey = useMemo(
    () => chatKeys.messages(currentUserId, activeConversationId),
    [currentUserId, activeConversationId],
  );

  // Deep link: /app/messages?userId=... or ?tutorId=... opens or creates the 1-to-1 room.
  const targetUserId = searchParams.get('userId');
  const targetTutorId = searchParams.get('tutorId');
  const requestedContactKey = currentUserId && !activeConversationId && (targetUserId || targetTutorId)
    ? `${currentUserId}:${targetUserId || ''}:${targetTutorId || ''}`
    : null;

  const openContactMutation = useMutation({
    mutationFn: async ({ ownerId, userId, tutorId }) => {
      const target = userId || (await tutorService.getTutorById(tutorId))?.userId;
      if (!target || target === ownerId) throw new Error('Invalid contact');
      return chatService.getOrCreateConversation(target);
    },
    onSuccess: (conv, { ownerId }) => {
      if (!conv?.id) return;
      const latestUserId = useAuthStore.getState().user?.id || useAuthStore.getState().user?.userId;
      if (latestUserId !== ownerId) return;
      queryClient.setQueryData(chatKeys.conversation(ownerId, conv.id), conv);
      setSearchParams({ conversationId: conv.id }, { replace: true });
    },
    retry: false,
  });
  const triggerOpenContact = openContactMutation.mutate;

  useEffect(() => {
    if (!requestedContactKey) {
      triggeredContactRef.current = null;
      return;
    }
    if (triggeredContactRef.current === requestedContactKey) return;
    triggeredContactRef.current = requestedContactKey;
    triggerOpenContact({ ownerId: currentUserId, userId: targetUserId, tutorId: targetTutorId });
  }, [requestedContactKey, currentUserId, targetUserId, targetTutorId, triggerOpenContact]);

  useEffect(() => {
    const trimmed = search.trim();
    if (!trimmed) {
      setDebouncedSearch('');
      return undefined;
    }
    const timer = window.setTimeout(() => setDebouncedSearch(trimmed), SEARCH_DEBOUNCE_MS);
    return () => window.clearTimeout(timer);
  }, [search]);

  useEffect(() => {
    sendIdempotencyKeysRef.current.clear();
  }, [currentUserId]);

  const conversationQuery = useInfiniteQuery({
    queryKey: conversationKey,
    enabled: Boolean(currentUserId),
    initialPageParam: null,
    queryFn: ({ pageParam }) => chatService.getConversations({
      cursor: pageParam,
      pageSize: INBOX_PAGE_SIZE,
      search: debouncedSearch,
      unreadOnly,
    }),
    getNextPageParam: (page) => (page.hasMore ? page.nextCursor : undefined),
    refetchInterval: realtimeConnected ? false : 60_000,
    refetchOnWindowFocus: !realtimeConnected,
  });

  const unreadCountQuery = useQuery({
    queryKey: chatKeys.unreadCount(currentUserId),
    queryFn: () => chatService.getUnreadCount(),
    enabled: Boolean(currentUserId),
    refetchInterval: realtimeConnected ? false : 60_000,
  });

  const isFiltered = Boolean(debouncedSearch || unreadOnly);
  const inbox = useMemo(() => {
    const flat = conversationQuery.data?.pages.flatMap((page) => page.items) || [];
    return [...new Map(flat.filter((item) => item.lastMessageId).map((item) => [item.id, item])).values()]
      .sort((a, b) => String(b.lastMessageAt || b.createdAt).localeCompare(String(a.lastMessageAt || a.createdAt)));
  }, [conversationQuery.data]);

  const listedConversation = inbox.find((item) => item.id === activeConversationId);
  // Show the opened contact immediately without exposing other empty threads.
  const requestedConversationQuery = useQuery({
    queryKey: chatKeys.conversation(currentUserId, activeConversationId),
    enabled: Boolean(currentUserId && activeConversationId && !listedConversation),
    queryFn: () => chatService.getConversation(activeConversationId),
    retry: false,
  });

  const activeConv = listedConversation || requestedConversationQuery.data;
  const conversations = isFiltered ? inbox : includeActiveConversation(inbox, activeConv);
  const waitingForRequested = activeConversationId && !activeConv && requestedConversationQuery.isLoading;
  const hasConversations = conversations.length > 0;

  const getOtherPerson = useCallback((conv) => {
    const otherIsStudent = conv.tutorUserId === currentUserId || user?.role === 'Tutor';
    return {
      name: (otherIsStudent ? conv.studentName : conv.tutorName) || 'Người dùng',
      avatar: otherIsStudent ? conv.studentAvatarUrl : conv.tutorAvatarUrl,
      role: otherIsStudent ? 'Học viên' : 'Gia sư',
    };
  }, [currentUserId, user?.role]);
  const activePerson = activeConv ? getOtherPerson(activeConv) : null;

  useLayoutEffect(() => {
    currentConversationRef.current = activeConversationId;
  }, [activeConversationId]);

  const messageQuery = useInfiniteQuery({
    queryKey: messageKey,
    enabled: Boolean(activeConv),
    initialPageParam: null,
    queryFn: ({ pageParam }) => chatService.getMessages(activeConversationId, { cursor: pageParam, pageSize: 50 }),
    getNextPageParam: (page) => (page.hasMore ? page.nextCursor : undefined),
    refetchInterval: realtimeConnected ? false : 15_000,
    refetchOnWindowFocus: !realtimeConnected,
  });

  const messages = useMemo(
    () => sortMessages(messageQuery.data?.pages.flatMap((page) => page.items) || []),
    [messageQuery.data],
  );

  useMarkConversationRead({
    queryClient,
    currentUserId,
    activeConversationId,
    activeConv,
    messages,
    isMessagesReady: messageQuery.isSuccess,
    hasOlderPages: Boolean(messageQuery.hasNextPage),
  });

  const sendMutation = useMutation({
    mutationFn: ({ conversationId, content, idempotencyKey }) => (
      chatService.sendMessage(conversationId, content, { idempotencyKey })
    ),
    onSuccess: (message, { ownerId, conversationId, draft, idempotencyKey }) => {
      const scopeKey = `${ownerId}:${conversationId}`;
      if (sendIdempotencyKeysRef.current.get(scopeKey)?.key === idempotencyKey) {
        sendIdempotencyKeysRef.current.delete(scopeKey);
      }

      const latestUserId = useAuthStore.getState().user?.id || useAuthStore.getState().user?.userId;
      if (latestUserId !== ownerId) return;

      const { existed } = upsertMessageInChatCache(queryClient, ownerId, message);
      if (!existed) {
        queryClient.invalidateQueries({ queryKey: chatKeys.conversations(ownerId) });
      }

      setDrafts((prev) => (prev[conversationId] === draft ? { ...prev, [conversationId]: '' } : prev));
      setSendErrors((prev) => ({ ...prev, [conversationId]: null }));
    },
    onError: (err, { ownerId, conversationId, idempotencyKey }) => {
      const scopeKey = `${ownerId}:${conversationId}`;
      if (!shouldKeepSendIdempotencyKey(err) && sendIdempotencyKeysRef.current.get(scopeKey)?.key === idempotencyKey) {
        sendIdempotencyKeysRef.current.delete(scopeKey);
      }
      setSendErrors((prev) => ({
        ...prev,
        [conversationId]: userFacingError(err, 'Chưa gửi được tin nhắn. Vui lòng thử lại.'),
      }));
    },
    onSettled: () => {
      sendingRef.current = false;
    },
  });

  const draft = drafts[activeConversationId] || '';
  const sendingHere = sendMutation.isPending && sendMutation.variables?.conversationId === activeConversationId;
  const sendError = sendErrors[activeConversationId];
  const composerDisabled = messageQuery.isPending || (messageQuery.isError && !messageQuery.data);

  const handleSend = (event) => {
    event?.preventDefault();
    if (sendingRef.current || !draft.trim() || !activeConv || sendMutation.isPending || composerDisabled) return;
    sendingRef.current = true;
    scrollToBottomRef.current = true;
    const trimmedContent = draft.trim();
    const idempotencyKey = getOrCreateDraftIdempotencyKey(sendIdempotencyKeysRef.current, {
      ownerId: currentUserId,
      conversationId: activeConversationId,
      content: trimmedContent,
    });
    sendMutation.mutate({
      ownerId: currentUserId,
      conversationId: activeConversationId,
      content: trimmedContent,
      draft,
      idempotencyKey,
    });
  };

  const selectConversation = (id) => {
    setSearchParams((previous) => {
      const next = new URLSearchParams(previous);
      if (id) next.set('conversationId', id);
      else next.delete('conversationId');
      return next;
    });
  };

  const enrollmentQuery = useMyEnrollments(
    currentUserId,
    isStudent && !isFiltered && conversationQuery.isSuccess && !hasConversations,
  );
  const activeEnrollments = enrollmentQuery.data?.items.filter((item) => item.status === 'Active') || [];
  const tutorUserIds = [...new Set(activeEnrollments.map((item) => item.tutorUserId).filter(Boolean))];

  const contactMutation = useMutation({
    mutationFn: ({ tutorUserId }) => chatService.getOrCreateConversation(tutorUserId),
    onSuccess: (conv, { ownerId }) => {
      const latestUserId = useAuthStore.getState().user?.id || useAuthStore.getState().user?.userId;
      if (latestUserId !== ownerId) return;
      queryClient.setQueryData(chatKeys.conversation(ownerId, conv.id), conv);
      setContactError(null);
      selectConversation(conv.id);
    },
    onError: (err) => setContactError(userFacingError(err, 'Chưa mở được cuộc trò chuyện. Vui lòng thử lại.')),
  });

  const renderWelcome = (noConversations) => (
    <div className="mx-auto flex max-w-md flex-col items-center px-5 py-10 text-center">
      <span className="mb-5 flex h-16 w-16 items-center justify-center rounded-2xl bg-brand-primary-50 text-primary">
        <Icon name="chat" size="xl" />
      </span>
      <h2 className="text-headline-3 font-semibold text-fg">
        {noConversations
          ? isStudent
            ? 'Bắt đầu kết nối với gia sư'
            : 'Kết nối với học viên của bạn'
          : 'Chọn một cuộc trò chuyện'}
      </h2>
      <p className="mt-3 text-body-reg leading-relaxed text-fg-secondary">
        {noConversations
          ? isStudent
            ? 'Trao đổi về khóa học, thống nhất lịch học và giải đáp những câu hỏi của bạn.'
            : 'Các cuộc trò chuyện với học viên sẽ xuất hiện tại đây khi hai bên bắt đầu liên hệ.'
          : 'Chọn hội thoại từ danh sách để xem và gửi tin nhắn.'}
      </p>
      {noConversations && isStudent && (
        <div className="mt-6">
          {tutorUserIds.length === 1 ? (
            <Button
              onClick={() => contactMutation.mutate({ ownerId: currentUserId, tutorUserId: tutorUserIds[0] })}
              loading={contactMutation.isPending}
              icon={<Icon name="chat" size="sm" />}
            >
              Liên hệ gia sư của tôi
            </Button>
          ) : (
            <Button as={Link} to={activeEnrollments.length ? '/student/dashboard' : '/tutors'}>
              {activeEnrollments.length ? 'Xem lớp học của tôi' : 'Khám phá gia sư'}
            </Button>
          )}
          {contactError && <p role="alert" className="mt-3 text-caption text-danger-strong">{contactError}</p>}
        </div>
      )}
    </div>
  );

  const unreadCount = Number(unreadCountQuery.data ?? inbox.filter((conv) => conv.unreadCount > 0).length) || 0;

  if (!activeConversationId && (targetUserId || targetTutorId)) {
    return (
      <Card padding="lg" variant="outlined" className="mx-auto max-w-lg rounded-2xl">
        {openContactMutation.isError ? (
          <>
            <h1 className="text-headline-3 text-fg">Chưa mở được cuộc trò chuyện</h1>
            <p className="mt-3 text-body-reg text-fg-secondary">
              Không thể liên hệ tài khoản này lúc này. Bạn có thể thử lại hoặc quay về danh sách tin nhắn.
            </p>
            <div className="mt-5 flex flex-wrap gap-3">
              <Button
                onClick={() => openContactMutation.mutate({ ownerId: currentUserId, userId: targetUserId, tutorId: targetTutorId })}
                loading={openContactMutation.isPending}
              >
                Thử lại
              </Button>
              <Button variant="outline" onClick={() => setSearchParams({})}>
                Về tin nhắn
              </Button>
            </div>
          </>
        ) : (
          <div role="status" className="text-body-reg text-fg-secondary">
            Đang mở cuộc trò chuyện…
          </div>
        )}
      </Card>
    );
  }

  return (
    <div className={cn('mx-auto max-w-[1200px]', activeConversationId ? 'space-y-2 md:space-y-4' : 'space-y-4')}>
      <nav aria-label="Đường dẫn tin nhắn" className={cn('text-caption text-fg-secondary', activeConversationId && 'hidden md:block')}>
        <ol className="flex items-center gap-2">
          <li>
            <Link to={dashboardPath} className="hover:text-primary focus-visible:underline">
              {isStudent ? 'Bàn học' : 'Bảng điều hành'}
            </Link>
          </li>
          <li aria-hidden="true">/</li>
          <li aria-current="page" className="font-medium text-fg">Tin nhắn</li>
        </ol>
      </nav>

      <h1 className={cn('text-headline-page text-fg', activeConversationId && 'sr-only md:not-sr-only')}>Tin nhắn</h1>

      <Card
        padding="none"
        variant="outlined"
        className={cn(
          'flex max-h-[900px] overflow-hidden rounded-2xl lg:h-[calc(100dvh-176px)]',
          activeConversationId
            ? 'h-[calc(100dvh-164px)] min-h-[240px] md:h-[calc(100dvh-230px)]'
            : 'h-[calc(100dvh-280px)] min-h-[280px]'
        )}
      >
        <ConversationSidebar
          conversations={conversations}
          activeConversationId={activeConversationId}
          search={search}
          debouncedSearch={debouncedSearch}
          unreadOnly={unreadOnly}
          unreadCount={unreadCount}
          isFiltered={isFiltered}
          conversationQuery={conversationQuery}
          getOtherPerson={getOtherPerson}
          onSearchChange={setSearch}
          onUnreadOnlyChange={setUnreadOnly}
          onResetFilters={() => {
            setSearch('');
            setDebouncedSearch('');
            setUnreadOnly(false);
          }}
          onSelectConversation={selectConversation}
          emptyMobileWelcome={renderWelcome(true)}
        />

        <section
          aria-label="Nội dung trò chuyện"
          className={cn('min-h-0 min-w-0 flex-1 flex-col bg-surface md:flex', activeConversationId ? 'flex' : 'hidden')}
        >
          {activeConv ? (
            <>
              <MessageThread
                activeConv={activeConv}
                activePerson={activePerson}
                activeConversationId={activeConversationId}
                currentUserId={currentUserId}
                isStudent={isStudent}
                messages={messages}
                messageQuery={messageQuery}
                realtimeDegraded={realtimeDegraded}
                currentConversationRef={currentConversationRef}
                scrollToBottomRef={scrollToBottomRef}
                onBack={() => selectConversation(null)}
              />
              <MessageComposer
                recipientName={activePerson.name}
                draft={draft}
                sendError={sendError}
                isPending={sendMutation.isPending}
                sendingHere={sendingHere}
                disabled={composerDisabled}
                onDraftChange={(value) => {
                  setDrafts((prev) => ({ ...prev, [activeConversationId]: value }));
                  setSendErrors((prev) => ({ ...prev, [activeConversationId]: null }));
                }}
                onSubmit={handleSend}
              />
            </>
          ) : conversationQuery.isLoading || waitingForRequested ? (
            <div className="p-6"><MessageSkeleton /></div>
          ) : activeConversationId && requestedConversationQuery.isError && requestedConversationQuery.error?.status !== 404 ? (
            <div className="flex flex-1 items-center justify-center p-8 text-center">
              <div>
                <h2 className="text-headline-3 text-fg">Chưa mở được cuộc trò chuyện</h2>
                <p className="mt-3 text-body-reg text-fg-secondary">Vui lòng thử lại để tiếp tục nhắn tin.</p>
                <Button
                  variant="outline"
                  className="mt-5"
                  onClick={() => requestedConversationQuery.refetch()}
                  loading={requestedConversationQuery.isFetching}
                >
                  Thử lại
                </Button>
              </div>
            </div>
          ) : conversationQuery.isError && !hasConversations ? (
            <div className="flex flex-1 items-center justify-center p-8 text-center">
              <div>
                <h2 className="text-headline-3 text-fg">Chưa tải được hội thoại</h2>
                <p className="mt-3 text-body-reg text-fg-secondary">Thử tải lại danh sách để tiếp tục nhắn tin.</p>
                <Button
                  variant="outline"
                  className="mt-5"
                  onClick={() => conversationQuery.refetch()}
                  loading={conversationQuery.isFetching}
                >
                  Thử lại
                </Button>
              </div>
            </div>
          ) : activeConversationId && !activeConv ? (
            <div className="flex flex-1 items-center justify-center p-8 text-center">
              <div>
                <h2 className="text-headline-3 text-fg">Không tìm thấy hội thoại</h2>
                <p className="mt-3 text-body-reg text-fg-secondary">
                  Cuộc trò chuyện không còn khả dụng hoặc bạn chưa có quyền truy cập.
                </p>
                <Button variant="outline" className="mt-5" onClick={() => selectConversation(null)}>
                  Về danh sách hội thoại
                </Button>
              </div>
            </div>
          ) : (
            <div className="flex flex-1 items-center justify-center">{renderWelcome(!hasConversations)}</div>
          )}
        </section>
      </Card>
    </div>
  );
}
