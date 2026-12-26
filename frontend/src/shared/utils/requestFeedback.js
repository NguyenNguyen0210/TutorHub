export const REQUEST_FEEDBACK_EVENT = 'tutorhub:request-feedback';

export function isWriteRequest(config) {
  return ['post', 'put', 'patch', 'delete'].includes(String(config?.method || '').toLowerCase());
}

export function reportWriteError(config, error, userId) {
  if (!isWriteRequest(config) || typeof window === 'undefined') return;
  const errorPresentation = ['inline', 'local'].includes(config.errorPresentation)
    ? config.errorPresentation
    : 'toast';
  window.dispatchEvent(new CustomEvent(REQUEST_FEEDBACK_EVENT, {
    detail: {
      status: 'error',
      userId: userId ?? null,
      errorPresentation,
      error,
    },
  }));
}

export function timeoutMessage(config) {
  const seconds = Math.max(1, Math.round((Number(config?.timeout) || 15000) / 1000));
  return isWriteRequest(config)
    ? `Quá thời gian chờ (${seconds} giây). Chưa xác nhận được kết quả. Thao tác có thể vẫn đang được xử lý; hãy kiểm tra trạng thái trước khi gửi lại.`
    : `Máy chủ chưa phản hồi sau ${seconds} giây. Vui lòng thử tải lại.`;
}
