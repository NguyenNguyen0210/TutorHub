// One in-flight operation per account across mounted forms in this tab.
const active = new Set();

function failure(code, resultId) {
  return Object.assign(new Error(code), { code, resultId });
}

export function requirePaymentRedirect(result) {
  if (!result?.paymentUrl) throw failure('OUTCOME_UNVERIFIED');
  return result;
}

async function fingerprint(payload) {
  const json = JSON.stringify(payload, (_, value) => {
    if (!value || typeof value !== 'object' || Array.isArray(value)) return value;
    return Object.fromEntries(Object.keys(value).sort().map(key => [key, value[key]]));
  });
  const hash = await crypto.subtle.digest('SHA-256', new TextEncoder().encode(json));
  return Array.from(new Uint8Array(hash)).join('.');
}

export function intentSlot(owner, operation) {
  return `tutorhub:financial:${owner}:${operation}`;
}

export function createFinancialRunner({ storage, currentUser, confirmRetry, lookup }) {
  return async function run(owner, operation, payload, send, endpoint) {
    function assertOwner() {
      if (!owner || currentUser() !== owner) throw failure('SESSION_CHANGED');
    }
    assertOwner();
    const slot = intentSlot(owner, operation);
    if (active.has(slot)) throw failure('IDEMPOTENCY_PROCESSING');
    active.add(slot);
    try {
      const checkingOnly = !send;
      const hash = checkingOnly ? null : await fingerprint(payload);
      assertOwner();
      const saved = JSON.parse(storage.getItem(slot) || 'null');

      // Reconcile using the original key, even after reload. Only the server knows
      // whether the write committed and whether a redirect is still valid.
      async function reconcile(attempt) {
        const previousEndpoint = attempt.endpoint ?? endpoint;
        const outcome = await lookup(attempt.key, previousEndpoint).catch(() => null);
        assertOwner();
        const changed = !checkingOnly && (attempt.fingerprint !== hash || previousEndpoint !== endpoint);
        if (outcome?.state === 'applied' && outcome.resultId) {
          storage.removeItem(slot);
          if (changed) throw failure('PREVIOUS_REQUEST_APPLIED', outcome.resultId);
          if (previousEndpoint.includes('/vnpay')) {
            if (!outcome.paymentUrl) throw failure('PAYMENT_REQUEST_CREATED', outcome.resultId);
            return { paymentUrl: outcome.paymentUrl };
          }
          return { id: outcome.resultId, recovered: true };
        }
        if (outcome?.state === 'notApplied') return null;
        if (changed) throw failure('IDEMPOTENCY_PAYLOAD_MISMATCH');
        if (outcome?.state === 'processing') throw failure('IDEMPOTENCY_PROCESSING');
        throw failure('OUTCOME_UNVERIFIED');
      }

      if (saved) {
        const result = await reconcile(saved);
        if (result) return result;
        if (!confirmRetry()) throw failure('RETRY_CANCELLED');
        assertOwner();
      }

      if (checkingOnly) {
        if (saved) storage.removeItem(slot);
        return null;
      }

      const attempt = { key: crypto.randomUUID(), fingerprint: hash, endpoint };
      storage.setItem(slot, JSON.stringify(attempt));
      let result;
      try {
        result = await send(attempt.key);
      } catch (error) {
        assertOwner();
        if (error.code === 'IDEMPOTENCY_PAYLOAD_MISMATCH') throw error;
        // Preserve business validation messages. A failure never triggers another POST.
        if (!error.code && error.status >= 400 && error.status < 500) throw error;
        const recovered = await reconcile(attempt);
        if (recovered) return recovered;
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
