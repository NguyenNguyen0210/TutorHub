import { cn } from '@/shared/lib/cn';
import { formatDateTime, formatRelativeTime } from '@/shared/utils/formatters';
import Button from '@/shared/components/ui/Button';
import Icon from '@/shared/components/ui/Icon';
import Avatar from '@/shared/components/ui/Avatar';
import Input from '@/shared/components/ui/Input';

function ConversationSkeleton() {
  return (
    <div role="status" aria-label="Đang tải hội thoại" className="space-y-5 p-4">
      {[0, 1, 2, 3].map((key) => (
        <div key={key} className="flex items-center gap-3" aria-hidden="true">
          <div className="h-10 w-10 shrink-0 rounded-full bg-neutral-200 motion-safe:animate-pulse" />
          <div className="flex-1 space-y-2">
            <div className="h-4 w-2/3 rounded bg-neutral-200 motion-safe:animate-pulse" />
            <div className="h-3 rounded bg-neutral-100 motion-safe:animate-pulse" />
          </div>
        </div>
      ))}
    </div>
  );
}

export default function ConversationSidebar({
  conversations,
  activeConversationId,
  search,
  debouncedSearch,
  unreadOnly,
  unreadCount,
  isFiltered,
  conversationQuery,
  getOtherPerson,
  onSearchChange,
  onUnreadOnlyChange,
  onResetFilters,
  onSelectConversation,
  emptyMobileWelcome,
}) {
  const hasConversations = conversations.length > 0;

  return (
    <aside
      aria-label="Danh sách hội thoại"
      className={cn(
        'w-full min-h-0 shrink-0 flex-col border-border bg-surface md:flex md:w-80 md:border-r',
        activeConversationId ? 'hidden' : 'flex',
      )}
    >
      <div className="space-y-4 border-b border-border p-4">
        <div className="flex items-center justify-between gap-2">
          <h2 className="font-semibold text-fg">Hội thoại</h2>
          {hasConversations && (
            <span className="rounded-full bg-neutral-100 px-2 py-0.5 text-caption tabular-nums text-fg-secondary">
              {conversations.length}{conversationQuery.hasNextPage ? '+' : ''}
            </span>
          )}
        </div>

        <div className="relative">
          <Icon name="search" size="sm" className="pointer-events-none absolute left-3 top-3.5 text-fg-secondary" />
          <Input
            type="search"
            value={search}
            onChange={(event) => onSearchChange(event.target.value)}
            placeholder="Tìm hội thoại…"
            aria-label="Tìm hội thoại theo tên"
            className="pl-9"
          />
        </div>

        <div className="flex gap-2" role="group" aria-label="Lọc hội thoại">
          {[false, true].map((value) => (
            <button
              type="button"
              key={String(value)}
              aria-pressed={unreadOnly === value}
              onClick={() => onUnreadOnlyChange(value)}
              className={cn(
                'inline-flex min-h-10 items-center gap-2 rounded-lg px-3 text-caption font-medium focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring',
                unreadOnly === value
                  ? 'bg-brand-primary-50 text-brand-primary-700'
                  : 'text-fg-secondary hover:bg-neutral-100',
              )}
            >
              {value ? 'Chưa đọc' : 'Tất cả'}
              {value && unreadCount > 0 && <span className="tabular-nums">{unreadCount}</span>}
            </button>
          ))}
        </div>
      </div>

      <div className="min-h-0 flex-1 overflow-y-auto">
        {conversationQuery.isLoading ? (
          <ConversationSkeleton />
        ) : conversationQuery.isError && !hasConversations ? (
          <div className="p-5">
            <p className="text-body-reg text-fg-secondary">Chưa tải được danh sách hội thoại.</p>
            <Button
              variant="outline"
              className="mt-4"
              onClick={() => conversationQuery.refetch()}
              loading={conversationQuery.isFetching}
            >
              Thử lại
            </Button>
          </div>
        ) : !hasConversations && !isFiltered ? (
          <>
            <p className="hidden px-4 py-6 text-caption text-fg-secondary md:block">Chưa có hội thoại.</p>
            <div className="md:hidden">{emptyMobileWelcome}</div>
          </>
        ) : conversations.length === 0 ? (
          <div className="p-5 text-body-reg text-fg-secondary">
            <p>{debouncedSearch ? 'Không tìm thấy hội thoại phù hợp.' : 'Không có hội thoại chưa đọc.'}</p>
            <button
              type="button"
              onClick={onResetFilters}
              className="mt-3 min-h-11 rounded font-medium text-primary focus-visible:ring-2 focus-visible:ring-ring"
            >
              Hiện tất cả hội thoại
            </button>
          </div>
        ) : (
          <>
            <ul>
              {conversations.map((conv) => {
                const person = getOtherPerson(conv);
                const selected = conv.id === activeConversationId;
                const unread = Number(conv.unreadCount) || 0;
                return (
                  <li key={conv.id}>
                    <button
                      type="button"
                      onClick={() => onSelectConversation(conv.id)}
                      aria-current={selected ? 'true' : undefined}
                      className={cn(
                        'flex w-full items-center gap-3 border-l-2 px-4 py-4 text-left transition-colors focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-inset focus-visible:ring-ring',
                        selected ? 'border-primary bg-brand-primary-50' : 'border-transparent hover:bg-neutral-50',
                      )}
                    >
                      <Avatar key={person.avatar || person.name} src={person.avatar} name={person.name} />
                      <span className="min-w-0 flex-1">
                        <span className="flex items-center justify-between gap-2">
                          <span className="truncate text-body-reg font-semibold text-fg">{person.name}</span>
                          {conv.lastMessageAt && (
                            <time
                              dateTime={conv.lastMessageAt}
                              title={formatDateTime(conv.lastMessageAt)}
                              className="shrink-0 text-[11px] text-fg-secondary"
                            >
                              {formatRelativeTime(conv.lastMessageAt)}
                            </time>
                          )}
                        </span>
                        <span className="mt-1 flex items-center gap-2">
                          <span className={cn('flex-1 truncate text-caption', unread > 0 ? 'font-semibold text-fg' : 'text-fg-secondary')}>
                            {conv.lastMessagePreview || 'Chưa có tin nhắn'}
                          </span>
                          {unread > 0 && (
                            <span
                              aria-label={`${unread} tin nhắn chưa đọc`}
                              className="flex h-5 min-w-5 items-center justify-center rounded-full bg-primary px-1.5 text-[11px] font-semibold text-white"
                            >
                              {unread > 99 ? '99+' : unread}
                            </span>
                          )}
                        </span>
                      </span>
                    </button>
                  </li>
                );
              })}
            </ul>

            {conversationQuery.hasNextPage && (
              <div className="p-3 text-center">
                <Button
                  size="sm"
                  variant="outline"
                  loading={conversationQuery.isFetchingNextPage}
                  disabled={conversationQuery.isFetching && !conversationQuery.isFetchingNextPage}
                  onClick={() => conversationQuery.fetchNextPage()}
                >
                  Tải thêm hội thoại
                </Button>
              </div>
            )}
          </>
        )}
      </div>

      {conversationQuery.isError && hasConversations && (
        <button
          type="button"
          onClick={() => conversationQuery.refetch()}
          className="border-t border-border p-3 text-caption text-primary"
        >
          Chưa cập nhật được hội thoại · Thử lại
        </button>
      )}
    </aside>
  );
}
