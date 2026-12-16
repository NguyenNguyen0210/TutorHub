// Only one writer per account and operation, including across mounted forms.
const active = new Set();
// Both VNPay redirect endpoints override the 24-hour IdempotentAttribute default.
export const VNPAY_RETENTION_HOURS = 1;

function failure(code) {
  return Object.assign(new Error(code), { code });
}

// A history match is a reason to stop, never proof that this exact intent succeeded.
export function historyAllowsRetry(history, amount, startedAt) {
  if (!Array.isArray(history?.items) || !Number.isFinite(amount) || !Number.isFinite(startedAt)) return false;
  const { items, pageNumber, pageSize, totalCount, totalPages, hasPreviousPage, hasNextPage } = history;
  if (pageNumber !== 1 || hasPreviousPage !== false ||
    !Number.isSafeInteger(pageSize) || pageSize <= 0 ||
    !Number.isSafeInteger(totalCount) || totalCount < 0 ||
    totalPages !== Math.ceil(totalCount / pageSize) || hasNextPage !== (totalPages > 1) ||
    items.length !== Math.min(totalCount, pageSize)) return false;

  const cutoff = startedAt - 60000;
  let oldest = Infinity;
  for (const item of items) {
    if (!Number.isFinite(item?.amount) || item.amount <= 0 || typeof item.requestedAt !== 'string') return false;
    // Npgsql timestamptz reads as UTC DateTime. System.Text.Json emits Z and at most seven fractional digits.
    if (!/^(?!0000)\d{4}-\d{2}-\d{2}T(?:[01]\d|2[0-3]):[0-5]\d:[0-5]\d(?:\.\d{1,7})?Z$/.test(item.requestedAt)) return false;
    const date = item.requestedAt.slice(0, 10);
    const calendar = new Date(date);
    if (!Number.isFinite(calendar.getTime()) || calendar.toISOString().slice(0, 10) !== date) return false;
    const time = Date.parse(item.requestedAt);
    if (!Number.isFinite(time) || time > oldest) return false;
    if (item.amount === amount && time >= cutoff) return false;
    oldest = time;
  }
  // The backend orders by requestedAt descending. Unseen rows must be outside the window.
  return !hasNextPage || oldest < cutoff;
}

export function requirePaymentRedirect(result) {
  if (!result?.paymentUrl) throw failure('OUTCOME_UNVERIFIED');
  return result;
}

export function createFinancialRunner({ storage, currentUser, confirmRetry }) {
  return async function run(owner, operation, payload, send, check, retentionHours = 24) {
    const assertOwner = () => {
      if (!owner || currentUser() !== owner) throw failure('SESSION_CHANGED');
    };
    assertOwner();
    const slot = `tutorhub:financial:${owner}:${operation}`;
    if (active.has(slot)) throw failure('IDEMPOTENCY_PROCESSING');
    active.add(slot);
    try {
      const bytes = new TextEncoder().encode(JSON.stringify(payload));
      const fingerprint = Array.from(new Uint8Array(await crypto.subtle.digest('SHA-256', bytes))).join('.');
      const saved = JSON.parse(storage.getItem(slot) || 'null');
      assertOwner();
      let attempt = saved;
      if (saved) {
        const expired = Date.now() - saved.startedAt >= retentionHours * 3600000;
        if (saved.fingerprint !== fingerprint) {
          if (!saved.rejected) throw failure('IDEMPOTENCY_PAYLOAD_MISMATCH');
          attempt = null;
        } else if (expired && !saved.failed) {
          // A Completed record may have been purged. Never recreate an unknown operation.
          await check(saved.startedAt).catch(() => null);
          assertOwner();
          throw failure('REPLAY_EXPIRED');
        } else if (saved.failed) {
          const verified = await check(saved.startedAt).catch(() => false);
          assertOwner();
          if (!verified || !confirmRetry()) throw failure('OUTCOME_UNVERIFIED');
          attempt = null;
        }
      }
      attempt ??= { key: crypto.randomUUID(), fingerprint, startedAt: Date.now() };
      // A fresh send may have an unknown outcome even if the preceding one was rejected.
      delete attempt.rejected;
      storage.setItem(slot, JSON.stringify(attempt));
      let result;
      try {
        result = await send(attempt.key);
      } catch (error) {
        assertOwner();
        if (error.code === 'IDEMPOTENCY_FAILED') {
          storage.setItem(slot, JSON.stringify({ ...attempt, failed: true }));
        } else if (!error.code && [400, 403, 404, 409, 422].includes(error.status)) {
          // A rejected business request is distinct from an unresolved key.
          storage.setItem(slot, JSON.stringify({ ...attempt, rejected: true }));
          throw error;
        }
        if (error.code !== 'IDEMPOTENCY_PAYLOAD_MISMATCH') {
          const clear = await check(attempt.startedAt).catch(() => null);
          assertOwner();
          if (clear === false && !error.code) throw failure('CHECK_HISTORY');
        }
        if ((!error.status && !error.code) || error.status >= 500) throw failure('OUTCOME_UNVERIFIED');
        throw error;
      }
      assertOwner();
      storage.removeItem(slot);
      return result;
    } finally {
      active.delete(slot);
    }
  };
}
