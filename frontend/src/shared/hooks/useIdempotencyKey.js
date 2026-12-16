import { useRef } from 'react';
import { useAuthStore } from '../../features/auth/store/authStore.js';
import { createFinancialRunner } from '../api/financialRecovery.js';

const ownerId = state => state.user?.id ?? state.user?.userId;

export function useFinancialRequest() {
  const owner = useAuthStore(ownerId);
  return (operation, payload, send, check, retentionHours) => {
    const run = createFinancialRunner({
      storage: window.sessionStorage,
      currentUser: () => ownerId(useAuthStore.getState()),
      confirmRetry: () => window.confirm('Bạn đã kiểm tra lịch sử và xác nhận giao dịch trước chưa được thực hiện? Chọn OK để tạo một giao dịch mới.'),
    });
    return run(owner, operation, payload, send, check, retentionHours);
  };
}

export function createIdempotencyKeyStore(generateKey = () => crypto.randomUUID()) {
  let current = null;

  return {
    getKey(payload) {
      const fingerprint = typeof payload === 'string' ? payload : JSON.stringify(payload ?? null);
      if (!current || current.fingerprint !== fingerprint) {
        current = { fingerprint, key: generateKey() };
      }
      return current.key;
    },
    reset() {
      current = null;
    },
  };
}

export function useIdempotencyKey() {
  const storeRef = useRef(null);
  if (!storeRef.current) {
    storeRef.current = createIdempotencyKeyStore();
  }
  return storeRef.current;
}
