export function includeActiveConversation(inbox, active) {
  if (!active?.id || inbox.some(item => item.id === active.id)) return inbox;
  return [active, ...inbox];
}

function toTimestampMs(value) {
  if (!value) return Number.NaN;
  const parsed = Date.parse(value);
  return Number.isFinite(parsed) ? parsed : Number.NaN;
}

export function compareMessageOrder(a, b) {
  const aMs = toTimestampMs(a?.createdAt);
  const bMs = toTimestampMs(b?.createdAt);
  if (Number.isFinite(aMs) && Number.isFinite(bMs)) {
    if (aMs !== bMs) return aMs - bMs;
  } else {
    const cmp = String(a?.createdAt || '').localeCompare(String(b?.createdAt || ''));
    if (cmp !== 0) return cmp;
  }
  return String(a?.id || '').toLowerCase().localeCompare(String(b?.id || '').toLowerCase());
}

export function sortMessages(items) {
  return [...new Map(items.map(item => [item.id, item])).values()].sort(compareMessageOrder);
}

export function isNewerMessageForConversation(conv, message) {
  if (!message?.id) return false;
  if (!conv?.lastMessageAt) return true;
  return compareMessageOrder(
    { createdAt: message.createdAt, id: message.id },
    { createdAt: conv.lastMessageAt, id: conv.lastMessageId }
  ) >= 0;
}
