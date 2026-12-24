import { useAuthStore } from '../../features/auth/store/authStore.js';
import api from '../api/api.js';
import { createFinancialRunner } from '../api/financialRecovery.js';

const ownerId = state => state.user?.id ?? state.user?.userId;

export function useFinancialRequest() {
  const owner = useAuthStore(ownerId);
  return (operation, payload, send, endpoint) => {
    const run = createFinancialRunner({
      storage: window.sessionStorage,
      currentUser: () => ownerId(useAuthStore.getState()),
      lookup: (key, path) => api.get('/idempotency/outcome', {
        headers: { 'Idempotency-Key': key },
        params: { endpoint: '/api/v1' + path },
        errorPresentation: 'local',
      }),
      confirmRetry: () => window.confirm('Máy chủ xác nhận yêu cầu trước chưa được thực hiện và đã kết thúc. Bạn có muốn gửi yêu cầu mới?'),
    });
    return run(owner, operation, payload, send, endpoint);
  };
}
