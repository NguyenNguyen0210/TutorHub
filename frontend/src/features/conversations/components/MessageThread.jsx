import React, { useLayoutEffect, useRef } from 'react';
import { Link } from 'react-router-dom';
import { cn } from '@/shared/lib/cn';
import { formatDateTime } from '@/shared/utils/formatters';
import Button from '@/shared/components/ui/Button';
import Icon from '@/shared/components/ui/Icon';
import Avatar from '@/shared/components/ui/Avatar';

export function MessageSkeleton() {
  return (
    <div role="status" aria-label="Đang tải tin nhắn" className="space-y-5 p-5">
      {[0, 1, 2, 3].map((key) => (
        <div
          key={key}
          aria-hidden="true"
          className={cn(
            'h-14 w-2/3 rounded-2xl bg-neutral-100 motion-safe:animate-pulse',
            key % 2 && 'ml-auto bg-brand-primary-50',
          )}
        />
      ))}
    </div>
  );
}

export default function MessageThread({
  activeConv,
  activePerson,
  activeConversationId,
  currentUserId,
  isStudent,
  messages,
  messageQuery,
  realtimeDegraded,
  currentConversationRef,
  scrollToBottomRef,
  onBack,
}) {
  const scrollRef = useRef(null);
  const scrollRestoreRef = useRef(null);

  useLayoutEffect(() => {
    scrollToBottomRef.current = true;
    scrollRestoreRef.current = null;
  }, [activeConversationId, scrollToBottomRef]);

  useLayoutEffect(() => {
    const element = scrollRef.current;
    if (!element) return;
    if (scrollRestoreRef.current) {
      const previous = scrollRestoreRef.current;
      element.scrollTop = element.scrollHeight - previous.height + previous.top;
      scrollRestoreRef.current = null;
    } else if (scrollToBottomRef.current) {
      element.scrollTop = element.scrollHeight;
    }
  }, [messages, activeConversationId, scrollToBottomRef]);

  const handleLoadOlder = async () => {
    const el = scrollRef.current;
    if (!el) return;
    const previous = { height: el.scrollHeight, top: el.scrollTop };
    const result = await messageQuery.fetchNextPage();
    if (result.isError || currentConversationRef.current !== activeConversationId) return;
    scrollRestoreRef.current = previous;
    // React may commit the query update before this promise resolves.
    requestAnimationFrame(() => {
      if (
        scrollRef.current
        && scrollRestoreRef.current === previous
        && currentConversationRef.current === activeConversationId
      ) {
        scrollRef.current.scrollTop = scrollRef.current.scrollHeight - previous.height + previous.top;
        scrollRestoreRef.current = null;
      }
    });
  };

  return (
    <>
      <header className="flex shrink-0 items-center gap-3 border-b border-border p-4">
        <button
          type="button"
          onClick={onBack}
          aria-label="Quay lại danh sách hội thoại"
          className="flex h-11 w-11 shrink-0 items-center justify-center rounded-xl text-fg-secondary hover:bg-neutral-100 focus-visible:ring-2 focus-visible:ring-ring md:hidden"
        >
          <Icon name="arrow_back" size="md" />
        </button>
        <Avatar key={activePerson.avatar || activePerson.name} src={activePerson.avatar} name={activePerson.name} />
        <div className="min-w-0 flex-1">
          <h2 className="truncate text-body-reg font-semibold text-fg">{activePerson.name}</h2>
          <p className="mt-1 text-caption text-fg-secondary">{activePerson.role}</p>
        </div>
        {isStudent && activeConv.tutorProfileId && (
          <Link
            to={`/tutors/${activeConv.tutorProfileId}`}
            className="inline-flex min-h-11 shrink-0 items-center rounded-lg px-2 text-caption font-medium text-primary hover:bg-brand-primary-50 focus-visible:ring-2 focus-visible:ring-ring"
          >
            Xem hồ sơ
          </Link>
        )}
      </header>

      {realtimeDegraded && (
        <p role="status" className="border-b border-border bg-neutral-100/80 px-4 py-1.5 text-caption text-fg-secondary">
          Kết nối realtime tạm gián đoạn — đang tự động đồng bộ tin nhắn định kỳ.
        </p>
      )}

      <div
        ref={scrollRef}
        onScroll={() => {
          const el = scrollRef.current;
          if (!el) return;
          scrollToBottomRef.current = el.scrollHeight - el.scrollTop - el.clientHeight < 120;
        }}
        className="min-h-0 flex-1 overflow-y-auto overscroll-contain bg-neutral-50/60"
      >
        {messageQuery.isPending ? (
          <MessageSkeleton />
        ) : messageQuery.isError && !messageQuery.data ? (
          <div className="p-6 text-center">
            <p className="text-body-reg text-fg-secondary">Chưa tải được tin nhắn.</p>
            <Button
              variant="outline"
              className="mt-4"
              onClick={() => messageQuery.refetch()}
              loading={messageQuery.isFetching}
            >
              Thử lại
            </Button>
          </div>
        ) : (
          <div className="space-y-4 p-4 sm:p-6">
            {messageQuery.hasNextPage && (
              <div className="text-center">
                <Button
                  size="sm"
                  variant="outline"
                  loading={messageQuery.isFetchingNextPage}
                  disabled={messageQuery.isFetching && !messageQuery.isFetchingNextPage}
                  onClick={handleLoadOlder}
                >
                  Xem tin nhắn trước
                </Button>
              </div>
            )}

            {messageQuery.isError && (
              <p className="text-center text-caption text-danger-strong">
                Chưa cập nhật được tin nhắn.{' '}
                <button
                  type="button"
                  onClick={() => messageQuery.refetch()}
                  className="min-h-11 rounded px-2 font-semibold underline focus-visible:ring-2 focus-visible:ring-ring"
                >
                  Thử lại
                </button>
              </p>
            )}

            {messages.length === 0 && (
              <p className="py-12 text-center text-body-reg leading-relaxed text-fg-secondary">
                Chưa có tin nhắn. Gửi lời chào để bắt đầu trao đổi.
              </p>
            )}

            {messages.map((message, index) => {
              const mine = message.senderUserId === currentUserId;
              const date = formatDateTime(message.createdAt, 'DD/MM/YYYY');
              const showDate = date && (index === 0 || date !== formatDateTime(messages[index - 1].createdAt, 'DD/MM/YYYY'));
              return (
                <React.Fragment key={message.id}>
                  {showDate && <p className="py-2 text-center text-[11px] text-fg-secondary">{date}</p>}
                  <div className={cn('flex flex-col gap-1', mine ? 'items-end' : 'items-start')}>
                    <div
                      className={cn(
                        'max-w-[90%] rounded-2xl px-4 py-3 text-body-reg leading-relaxed sm:max-w-[80%]',
                        mine
                          ? 'rounded-br-md bg-primary text-white'
                          : 'rounded-bl-md border border-border bg-surface text-fg',
                      )}
                    >
                      {message.content && (
                        <p className="whitespace-pre-wrap break-words [overflow-wrap:anywhere]">{message.content}</p>
                      )}
                    </div>
                    {message.createdAt && (
                      <time
                        dateTime={message.createdAt}
                        title={formatDateTime(message.createdAt)}
                        className="px-1 text-[11px] text-fg-secondary"
                      >
                        {formatDateTime(message.createdAt, 'HH:mm')}
                      </time>
                    )}
                  </div>
                </React.Fragment>
              );
            })}
          </div>
        )}
      </div>
    </>
  );
}
