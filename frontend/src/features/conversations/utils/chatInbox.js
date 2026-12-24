import { chatKeys } from '../../../shared/utils/workspaceActivity.js';

export function includeActiveConversation(inbox, active) {
  if (!active?.id || inbox.some(item => item.id === active.id)) return inbox;
  return [active, ...inbox];
}

// Parse ISO-8601 timestamps without losing PostgreSQL microsecond / .NET 100ns precision.
function parseTimestamp(value) {
  if (!value) return null;
  const text = String(value).trim();
  const match = text.match(/^(.*?T\d{2}:\d{2}:\d{2})(?:\.(\d+))?(Z|[+-]\d{2}:?\d{2})?$/i);
  if (!match) {
    const ms = Date.parse(text);
    if (!Number.isFinite(ms)) return null;
    const wholeSecMs = Math.floor(ms / 1000) * 1000;
    return { wholeSecMs, fracNs: (ms - wholeSecMs) * 1_000_000 };
  }
  const [, base, frac = '', tz = ''] = match;
  const wholeSecMs = Date.parse(`${base}${tz}`);
  if (!Number.isFinite(wholeSecMs)) return null;
  const fracNs = Number(frac.slice(0, 9).padEnd(9, '0'));
  return { wholeSecMs, fracNs };
}

function compareUuidOrder(aId, bId) {
  const left = String(aId || '').toLowerCase();
  const right = String(bId || '').toLowerCase();
  if (left < right) return -1;
  if (left > right) return 1;
  return 0;
}

export function compareMessageOrder(a, b) {
  const aTs = parseTimestamp(a?.createdAt);
  const bTs = parseTimestamp(b?.createdAt);
  if (aTs && bTs) {
    if (aTs.wholeSecMs !== bTs.wholeSecMs) return aTs.wholeSecMs - bTs.wholeSecMs;
    if (aTs.fracNs !== bTs.fracNs) return aTs.fracNs - bTs.fracNs;
  } else {
    const cmp = String(a?.createdAt || '').localeCompare(String(b?.createdAt || ''));
    if (cmp !== 0) return cmp;
  }
  return compareUuidOrder(a?.id, b?.id);
}

// Merge two copies of the same message without letting stale unread payloads clear read state.
export function mergeMessageRecord(existing, incoming) {
  if (!existing) return incoming;
  if (!incoming) return existing;
  return {
    ...existing,
    ...incoming,
    senderName: incoming.senderName || existing.senderName || '',
    senderAvatarUrl: incoming.senderAvatarUrl ?? existing.senderAvatarUrl ?? null,
    isRead: Boolean(existing.isRead || incoming.isRead),
    readAt: existing.readAt || incoming.readAt || null,
  };
}

export function sortMessages(items) {
  const byId = new Map();
  for (const item of items || []) {
    if (!item?.id) continue;
    byId.set(item.id, mergeMessageRecord(byId.get(item.id), item));
  }
  return [...byId.values()].sort(compareMessageOrder);
}

// Keep the same Idempotency-Key across retries when the server outcome is unknown or still in progress.
export function shouldKeepSendIdempotencyKey(error) {
  const status = Number(error?.status) || 0;
  if (status === 0 || status === 408 || status === 502 || status === 503 || status === 504) {
    return true;
  }
  if (status === 409 && error?.code === 'IDEMPOTENCY_PROCESSING') {
    return true;
  }
  return false;
}

// Reuse one Idempotency-Key per unchanged draft so retrying after timeout replays instead of duplicating.
export function getOrCreateDraftIdempotencyKey(store, { ownerId, conversationId, content }) {
  const scopeKey = `${ownerId}:${conversationId}`;
  const existing = store.get(scopeKey);
  if (existing && existing.content === content) {
    return existing.key;
  }
  const key = `msg-${crypto.randomUUID()}`;
  store.set(scopeKey, { key, content });
  return key;
}

// Pick the newest incoming message currently loaded in this room as the read cutoff.
export function getReadCutoffMessage(sortedMessages, conversationId, currentUserId) {
  if (!conversationId || !currentUserId || !Array.isArray(sortedMessages) || sortedMessages.length === 0) {
    return null;
  }
  for (let i = sortedMessages.length - 1; i >= 0; i--) {
    const msg = sortedMessages[i];
    if (msg?.id && msg.conversationId === conversationId && msg.senderUserId && msg.senderUserId !== currentUserId) {
      return msg;
    }
  }
  return null;
}

export function getOldestLoadedMessage(sortedMessages, conversationId) {
  if (!conversationId || !Array.isArray(sortedMessages) || sortedMessages.length === 0) return null;
  for (let i = 0; i < sortedMessages.length; i++) {
    const msg = sortedMessages[i];
    if (msg?.id && msg.conversationId === conversationId) return msg;
  }
  return null;
}

export function hasUnreadIncomingMessages(sortedMessages, conversationId, currentUserId) {
  if (!conversationId || !currentUserId || !Array.isArray(sortedMessages)) return false;
  return sortedMessages.some(
    msg => msg?.id && msg.conversationId === conversationId && msg.senderUserId && msg.senderUserId !== currentUserId && !msg.isRead
  );
}

export function mergeAckedReadRange(previous, { from = null, to }) {
  if (!to?.id) return previous || null;
  if (!previous?.to) return { from: from || null, to };
  const nextTo = compareMessageOrder(to, previous.to) > 0 ? to : previous.to;
  const nextFrom = (!from || !previous.from)
    ? null
    : (compareMessageOrder(from, previous.from) < 0 ? from : previous.from);
  return { from: nextFrom, to: nextTo };
}

export function shouldSendReadReceipt({
  isDocumentHidden,
  conversationId,
  cutoff,
  lowerBound = null,
  hasUnread,
  ackedRange = null,
  inFlightCutoff = null,
}) {
  if (isDocumentHidden || !conversationId || !cutoff?.id || !hasUnread) return false;
  if (inFlightCutoff) return false;
  if (ackedRange?.to) {
    const upperCovered = compareMessageOrder(cutoff, ackedRange.to) <= 0;
    const lowerCovered = !ackedRange.from
      || (Boolean(lowerBound) && compareMessageOrder(lowerBound, ackedRange.from) >= 0);
    if (upperCovered && lowerCovered) return false;
  }
  return true;
}

export function upsertMessageInInfinitePages(previous, incoming) {
  if (!previous || !Array.isArray(previous.pages) || previous.pages.length === 0 || !incoming?.id) {
    return { next: previous, existed: false };
  }

  let existingIndex = -1;
  let existingRecord = null;
  for (let pageIndex = 0; pageIndex < previous.pages.length; pageIndex++) {
    const found = (previous.pages[pageIndex]?.items || []).find(item => item?.id === incoming.id);
    if (found) {
      existingRecord = mergeMessageRecord(existingRecord, found);
      if (existingIndex === -1) existingIndex = pageIndex;
    }
  }

  if (existingIndex !== -1) {
    const merged = mergeMessageRecord(existingRecord, incoming);
    const pages = previous.pages.map((page, pageIndex) => {
      const items = page?.items || [];
      if (pageIndex === existingIndex) {
        let replaced = false;
        const nextItems = [];
        for (const item of items) {
          if (item?.id === incoming.id) {
            if (!replaced) {
              nextItems.push(merged);
              replaced = true;
            }
          } else {
            nextItems.push(item);
          }
        }
        return { ...page, items: nextItems };
      }
      if (!items.some(item => item?.id === incoming.id)) return page;
      return { ...page, items: items.filter(item => item?.id !== incoming.id) };
    });
    return { next: { ...previous, pages }, existed: true };
  }

  const pages = previous.pages.map((page, pageIndex) => (
    pageIndex === 0
      ? { ...page, items: sortMessages([...(page?.items || []), incoming]) }
      : page
  ));
  return { next: { ...previous, pages }, existed: false };
}

// Single message-thread cache updater shared by HTTP POST response and SignalR ReceiveMessage.
export function upsertMessageInChatCache(queryClient, userId, message) {
  if (!queryClient || !userId || !message?.id || !message?.conversationId) {
    return { existed: false };
  }

  let existed = false;
  queryClient.setQueryData(chatKeys.messages(userId, message.conversationId), (previous) => {
    const result = upsertMessageInInfinitePages(previous, message);
    existed = result.existed;
    return result.next;
  });
  return { existed };
}

// Mark already-loaded incoming messages within [lowerBound..cutoff] as read in the thread cache.
// Unread counts and inbox previews are refreshed from the server via TanStack Query.
export function markMessagesReadInCache(queryClient, {
  userId,
  conversationId,
  cutoff,
  lowerBound = null,
}) {
  if (!queryClient || !userId || !conversationId || !cutoff?.id) return;

  const nowIso = new Date().toISOString();
  queryClient.setQueryData(chatKeys.messages(userId, conversationId), (previous) => {
    if (!previous || !Array.isArray(previous.pages)) return previous;
    return {
      ...previous,
      pages: previous.pages.map(page => ({
        ...page,
        items: (page?.items || []).map(item => {
          if (
            item?.id
            && item.conversationId === conversationId
            && item.senderUserId
            && item.senderUserId !== userId
            && !item.isRead
            && compareMessageOrder(item, cutoff) <= 0
            && (!lowerBound || compareMessageOrder(item, lowerBound) >= 0)
          ) {
            return { ...item, isRead: true, readAt: item.readAt || nowIso };
          }
          return item;
        }),
      })),
    };
  });
}
