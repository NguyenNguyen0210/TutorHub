/**
 * Chat Service — /api/v1/conversations
 *
 * Verified payloads:
 * - GET  /conversations               → CursorPagedResult<ConversationDto>
 * - POST /conversations               → ConversationDto (body { targetUserId })
 * - GET  /conversations/{id}/messages → CursorPagedResult<MessageDto>
 * - POST /conversations/{id}/messages → MessageDto (body { content })
 * - PUT  /conversations/{id}/read     → số message đã đọc
 */
import api from '../../../shared/api/api.js';

function toNumber(value, fallback = 0) {
  const parsed = Number(value);
  return Number.isFinite(parsed) ? parsed : fallback;
}

export function normalizeConversation(raw = {}) {
  return {
    id: raw.id,
    studentProfileId: raw.studentProfileId ?? null,
    studentUserId: raw.studentUserId ?? null,
    studentName: raw.studentName ?? null,
    studentAvatarUrl: raw.studentAvatarUrl ?? null,
    tutorProfileId: raw.tutorProfileId ?? null,
    tutorUserId: raw.tutorUserId ?? null,
    tutorName: raw.tutorName ?? null,
    tutorAvatarUrl: raw.tutorAvatarUrl ?? null,
    createdAt: raw.createdAt ?? null,
    lastMessageId: raw.lastMessageId ?? null,
    lastMessageAt: raw.lastMessageAt ?? null,
    lastMessagePreview: raw.lastMessagePreview ?? null,
    unreadCount: toNumber(raw.unreadCount, 0),
  };
}

export function normalizeMessage(raw = {}) {
  return {
    id: raw.id,
    conversationId: raw.conversationId ?? null,
    senderUserId: raw.senderUserId ?? null,
    senderName: raw.senderName || '',
    senderAvatarUrl: raw.senderAvatarUrl ?? null,
    content: raw.content || '',
    isRead: Boolean(raw.isRead),
    readAt: raw.readAt ?? null,
    createdAt: raw.createdAt ?? null,
  };
}

/** CursorPagedResult<T> → giữ `nextCursor`/`hasMore` để UI phân trang tiếp. */
function normalizeCursorPaged(raw, normalizeItem) {
  const source = Array.isArray(raw?.items) ? raw.items : [];
  return {
    items: source.map(normalizeItem),
    nextCursor: raw?.nextCursor ?? null,
    hasMore: Boolean(raw?.hasMore),
  };
}

export const chatService = {
  /**
   * GET /conversations → CursorPagedResult<ConversationDto>
   */
  async getConversations({ cursor = null, pageSize = 20, search = '', unreadOnly = false } = {}) {
    const params = { pageSize };
    if (cursor) params.cursor = cursor;
    const trimmedSearch = String(search || '').trim();
    if (trimmedSearch) params.search = trimmedSearch;
    if (unreadOnly) params.unreadOnly = true;
    const res = await api.get('/conversations', { params });
    return normalizeCursorPaged(res, normalizeConversation);
  },

  async getConversation(conversationId) {
    return normalizeConversation(await api.get(`/conversations/${conversationId}`));
  },

  /** GET /conversations/unread-count → { unreadCount } */
  async getUnreadCount() {
    const res = await api.get('/conversations/unread-count');
    return Number(res?.unreadCount) || 0;
  },

  /**
   * GET /conversations/{id}/messages → CursorPagedResult<MessageDto>
   */
  async getMessages(conversationId, { cursor = null, pageSize = 50 } = {}) {
    const params = { pageSize };
    if (cursor) params.cursor = cursor;
    const res = await api.get(`/conversations/${conversationId}/messages`, { params });
    return normalizeCursorPaged(res, normalizeMessage);
  },

  /** POST /conversations/{id}/messages → MessageDto */
  async sendMessage(conversationId, content, { idempotencyKey } = {}) {
    const headers = {
      'Idempotency-Key': idempotencyKey || `msg-${crypto.randomUUID()}`,
    };
    const res = await api.post(`/conversations/${conversationId}/messages`, { content }, {
      errorPresentation: 'local',
      headers,
    });
    return normalizeMessage(res);
  },

  /** PUT /conversations/{id}/read → số message đã đánh dấu đã đọc */
  async markConversationAsRead(conversationId, lastReadMessageId = null, firstReadMessageId = null) {
    const params = {};
    if (lastReadMessageId) params.lastReadMessageId = lastReadMessageId;
    if (firstReadMessageId) params.firstReadMessageId = firstReadMessageId;
    const config = Object.keys(params).length > 0 ? { params } : undefined;
    return api.put(`/conversations/${conversationId}/read`, null, config);
  },

  /**
   * POST /conversations → ConversationDto
   * Get or create a 1-to-1 conversation with the target user.
   */
  async getOrCreateConversation(targetUserId) {
    const res = await api.post('/conversations', { targetUserId }, { errorPresentation: 'local' });
    return normalizeConversation(res);
  },
};

export default chatService;
