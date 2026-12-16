import axios from 'axios';
import { API_BASE_URL } from '../config/constants.js';
import { useAuthStore } from '../../features/auth/store/authStore.js';
import { startRequestFeedback, finishRequestFeedback, timeoutMessage } from '../utils/requestFeedback.js';

export function generateCorrelationId() {
  return `corr-${crypto.randomUUID()}`;
}

/**
 * P1: lỗi có cấu trúc. UI cần phân biệt "hết hạn giữ chỗ" (409) với "mất mạng" (0)
 * hay "chưa đăng nhập" (401) — trước đây mọi lỗi bị nén thành `new Error(message)`
 * nên không thể branch, chỉ hiển thị được một câu chung.
 */
export class ApiError extends Error {
  constructor(message, { status = 0, code = null, errors = [], traceId = null, kind = 'unknown' } = {}) {
    super(message);
    this.name = 'ApiError';
    this.status = status;
    this.code = code;
    this.errors = errors;
    this.traceId = traceId;
    this.kind = kind;
  }
}

function kindForStatus(status) {
  if (!status) return 'network';
  if (status === 401) return 'unauthorized';
  if (status === 403) return 'forbidden';
  if (status === 404) return 'notFound';
  if (status === 409) return 'conflict';
  if (status === 429) return 'throttled';
  if (status >= 500) return 'server';
  return 'validation';
}

/** Chuẩn hoá lỗi axios/envelope thành ApiError (giữ errors[] + traceId của backend). */
export function toApiError(error) {
  if (error instanceof ApiError) return error;
  const response = error?.response;
  const payload = response?.data;
  const status = response?.status ?? 0;
  const errorsList = Array.isArray(payload?.errors) ? payload.errors : [];

  let msg = payload?.message || error?.message || 'Đã có lỗi xảy ra';
  const timedOut = ['ECONNABORTED', 'ETIMEDOUT'].includes(error?.code);
  if (timedOut) msg = timeoutMessage(error.config);
  else if (!response && error?.code === 'ERR_NETWORK') msg = 'Kết nối bị gián đoạn. Chưa nhận được kết quả; hãy kiểm tra trạng thái trước khi gửi lại.';

  const isGeneric =
    !msg ||
    msg.includes('A business conflict or duplicate resource was detected') ||
    msg.includes('Validation failed') ||
    msg.includes('The requested resource could not be found') ||
    msg.includes('Request failed with status code');

  if (isGeneric && errorsList.length > 0 && typeof errorsList[0] === 'string') {
    msg = errorsList[0];
  }

  return new ApiError(msg, {
    status,
    errors: errorsList,
    code: payload?.code,
    traceId: payload?.traceId ?? response?.headers?.['x-correlation-id'] ?? null,
    kind: timedOut ? 'timeout' : kindForStatus(status),
  });
}

export const api = axios.create({
  baseURL: API_BASE_URL,
  headers: {
    'Content-Type': 'application/json',
  },
  timeout: 15000,
});

// 401 ở chính các endpoint thông tin đăng nhập là sai thông tin, không phải token hết hạn.
const CREDENTIAL_URL_PATTERN = /^(?:\/api\/v1)?\/?auth\/(login|register|refresh|logout|google|forgot-password|verify-reset-otp|reset-password|change-password)/i;
let refreshPromise = null;

function getSessionUserId(authState) {
  return authState?.user?.id ?? authState?.user?.userId ?? null;
}

function isConfirmedAuthRejection(error) {
  const status = error?.response?.status ?? error?.status ?? 0;
  return status === 400 || status === 401 || status === 403;
}

async function performTokenRefresh(refreshingUserId, refreshToken) {
  try {
    // Gọi thẳng axios để không đi qua interceptor (tránh đệ quy refresh).
    const refreshResponse = await axios.post(
      `${API_BASE_URL}/auth/refresh`,
      { refreshToken },
      { timeout: 15000 }
    );

    const authState = useAuthStore.getState();
    if (getSessionUserId(authState) !== refreshingUserId || authState.refreshToken !== refreshToken) {
      throw new ApiError('Session changed during token refresh.', { status: 401, kind: 'unauthorized' });
    }

    const newAccessToken = refreshResponse.data?.data?.accessToken;
    if (!newAccessToken) {
      authState.logout();
      throw new ApiError('Phiên đăng nhập đã hết hạn. Vui lòng đăng nhập lại.', { status: 401, kind: 'unauthorized' });
    }

    authState.login(
      authState.user,
      {
        accessToken: newAccessToken,
        refreshToken: refreshResponse.data?.data?.refreshToken || refreshToken,
      },
      authState.rememberMe
    );

    return newAccessToken;
  } catch (refreshErr) {
    const currentSession = useAuthStore.getState();
    if (
      isConfirmedAuthRejection(refreshErr) &&
      getSessionUserId(currentSession) === refreshingUserId &&
      currentSession.refreshToken === refreshToken
    ) {
      currentSession.logout();
    }
    throw toApiError(refreshErr);
  }
}

function refreshAccessTokenOnce(refreshingUserId, refreshToken) {
  if (!refreshPromise) {
    refreshPromise = performTokenRefresh(refreshingUserId, refreshToken).finally(() => {
      refreshPromise = null;
    });
  }
  return refreshPromise;
}

export async function refreshSessionToken() {
  const authState = useAuthStore.getState();
  const userId = getSessionUserId(authState);
  if (!userId || !authState.isAuthenticated || !authState.refreshToken) {
    throw new ApiError('Phiên đăng nhập đã hết hạn. Vui lòng đăng nhập lại.', { status: 401, kind: 'unauthorized' });
  }
  return refreshAccessTokenOnce(userId, authState.refreshToken);
}

// Request Interceptor: Gắn Bearer Token, session snapshot và Correlation ID
api.interceptors.request.use(
  (config) => {
    const authState = useAuthStore.getState();
    startRequestFeedback(config, authState.user?.id);
    if (!config._retry) {
      config._sessionUserId = getSessionUserId(authState);
      config._requestToken = authState.accessToken ?? null;
    }
    if (authState.accessToken) {
      config.headers.Authorization = `Bearer ${authState.accessToken}`;
    }
    if (!config.headers['X-Correlation-ID']) {
      config.headers['X-Correlation-ID'] = generateCorrelationId();
    }
    return config;
  },
  (error) => Promise.reject(error)
);

// Response Interceptor: bóc tách ApiResponse<T> ĐÚNG MỘT LẦN và silent refresh token bằng Shared Promise.
api.interceptors.response.use(
  (response) => {
    const resData = response.data;

    if (resData && typeof resData.success === 'boolean') {
      if (resData.success) {
        finishRequestFeedback(response.config);
        // Caller nhận thẳng payload; KHÔNG đọc thêm `.data` ở tầng service/page.
        return resData.data;
      }
      const errorsList = Array.isArray(resData.errors) ? resData.errors : [];
      let msg = resData.message || 'Lỗi xử lý nghiệp vụ';
      if ((!msg || msg.includes('Validation failed') || msg.includes('A business conflict')) && errorsList.length > 0) {
        msg = errorsList[0];
      }
      const error = new ApiError(msg, {
        status: response.status,
        errors: errorsList,
        code: resData.code,
        traceId: resData.traceId ?? null,
        kind: 'business',
      });
      finishRequestFeedback(response.config, error);
      return Promise.reject(error);
    }

    finishRequestFeedback(response.config);
    return resData;
  },
  async (error) => {
    const originalRequest = error.config ?? {};
    const rejectWithFeedback = (failure) => {
      const publicError = toApiError(failure);
      finishRequestFeedback(originalRequest, publicError);
      return Promise.reject(publicError);
    };

    const status = error.response?.status;
    const isCredentialCall = CREDENTIAL_URL_PATTERN.test(originalRequest.url ?? '');

    if (status === 401 && !isCredentialCall && !originalRequest._retry) {
      const currentAuth = useAuthStore.getState();
      const currentUserId = getSessionUserId(currentAuth);

      // Không refresh/replay request của phiên cũ dưới tài khoản mới hoặc sau khi logout.
      if (originalRequest._sessionUserId !== currentUserId) {
        return rejectWithFeedback(error);
      }

      originalRequest._retry = true;

      // Response 401 cũ trả về muộn sau khi token đã được xoay trong cùng phiên: replay 1 lần, không gọi /refresh nữa.
      if (currentAuth.accessToken && originalRequest._requestToken && currentAuth.accessToken !== originalRequest._requestToken) {
        originalRequest.headers = { ...originalRequest.headers, Authorization: `Bearer ${currentAuth.accessToken}` };
        return api(originalRequest);
      }

      if (!currentAuth.refreshToken) {
        return rejectWithFeedback(error);
      }

      let newAccessToken;
      try {
        newAccessToken = await refreshAccessTokenOnce(currentUserId, currentAuth.refreshToken);
      } catch (refreshErr) {
        return rejectWithFeedback(refreshErr);
      }

      const postRefreshAuth = useAuthStore.getState();
      if (getSessionUserId(postRefreshAuth) !== originalRequest._sessionUserId) {
        return rejectWithFeedback(new ApiError('Session changed during token refresh.', { status: 401, kind: 'unauthorized' }));
      }

      originalRequest.headers = { ...originalRequest.headers, Authorization: `Bearer ${newAccessToken}` };
      return api(originalRequest);
    }

    return rejectWithFeedback(error);
  }
);

export default api;
