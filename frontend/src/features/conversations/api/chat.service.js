/**
 * Chat Service — /api/v1/conversations
 *
 * Verified payloads:
 * - GET  /conversations                     → CursorPagedResult<ConversationDto>
 * - POST /conversations                      → ConversationDto (body { targetUserId })
 * - GET  /conversations/{id}/messages       → CursorPagedResult<MessageDto>
 * - POST /conversations/{id}/messages       → MessageDto (body { content, attachmentKey... })
 * - PUT  /conversations/{id}/read           → số message đã đọc
 * - POST /conversations/{id}/messages/attachment → AttachmentUploadResponseDto (body FormData { file })
 */
import api from '../../../shared/api/api.js';
import { notifyWorkspaceActivityChanged } from '../../../shared/utils/workspaceActivity.js';
import { createAuthenticatedHubConnection } from '../../../shared/api/signalrConnection.js';

/**
 * Tạo kết nối SignalR realtime tới /hubs/chat.
 */
export function createChatHubConnection() {
  const hubUrl = import.meta.env.VITE_SIGNALR_HUB_URL || 'http://localhost:5129/hubs/chat';
  return createAuthenticatedHubConnection(hubUrl);
}

function toNumber(value, fallback = 0) {
  const parsed = Number(value);
  return Number.isFinite(parsed) ? parsed : fallback;
}

function normalizeConversation(raw = {}) {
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

function normalizeMessage(raw = {}) {
  return {
    id: raw.id,
    conversationId: raw.conversationId ?? null,
    senderUserId: raw.senderUserId ?? null,
    senderName: raw.senderName || '',
    senderAvatarUrl: raw.senderAvatarUrl ?? null,
    content: raw.content || '',
    attachmentKey: raw.attachmentKey ?? null,
    attachmentName: raw.attachmentName ?? null,
    attachmentContentType: raw.attachmentContentType ?? null,
    attachmentSize: raw.attachmentSize ?? null,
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
  async getConversations({ cursor = null, pageSize = 20 } = {}) {
    const params = { pageSize };
    if (cursor) params.cursor = cursor;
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
  async sendMessage(conversationId, content, attachment = null) {
    const body = { content };
    if (attachment?.attachmentKey) {
      body.attachmentKey = attachment.attachmentKey;
    }
    const res = await api.post(`/conversations/${conversationId}/messages`, body, { errorPresentation: 'local' });
    return normalizeMessage(res);
  },

  /** PUT /conversations/{id}/read → số message đã đánh dấu đã đọc */
  async markConversationAsRead(conversationId, lastReadMessageId = null) {
    const config = lastReadMessageId ? { params: { lastReadMessageId } } : undefined;
    const result = await api.put(`/conversations/${conversationId}/read`, null, config);
    notifyWorkspaceActivityChanged();
    return result;
  },

  /**
   * POST /conversations → ConversationDto
   * Get or create a 1-to-1 conversation with the target user.
   */
  async getOrCreateConversation(targetUserId) {
    const res = await api.post('/conversations', { targetUserId }, { errorPresentation: 'local' });
    return normalizeConversation(res);
  },

  /**
   * POST /conversations/{id}/messages/attachment
   * Body: FormData with file
   * Returns: AttachmentUploadResponseDto { storageKey, fileName, contentType, sizeBytes }
   */
  async uploadAttachment(conversationId, file) {
    const formData = new FormData();
    formData.append('file', file);
    return api.post(`/conversations/${conversationId}/messages/attachment`, formData, {
      errorPresentation: 'local',
      headers: { 'Content-Type': 'multipart/form-data' },
    });
  },
  async downloadAttachment(conversationId, storageKey) {
    return api.get(`/conversations/${conversationId}/messages/attachments/${encodeURIComponent(storageKey)}`, { responseType: 'blob' });
  },
};

export default chatService;
