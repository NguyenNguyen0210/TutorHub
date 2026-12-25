import { safeReturnUrl } from '../../../shared/utils/authRedirect.js';

export const GOOGLE_OAUTH_CALLBACK_PATH = '/auth/google/callback';
export const GOOGLE_OAUTH_STATE_KEY = 'tutorhub_google_oauth_state';
export const GOOGLE_OAUTH_STATE_TTL_MS = 10 * 60 * 1000;

function generateRandomToken() {
  if (typeof globalThis.crypto?.randomUUID === 'function') {
    return globalThis.crypto.randomUUID().replace(/-/g, '');
  }
  if (typeof globalThis.crypto?.getRandomValues === 'function') {
    const bytes = new Uint8Array(16);
    globalThis.crypto.getRandomValues(bytes);
    return Array.from(bytes, (b) => b.toString(16).padStart(2, '0')).join('');
  }
  return `${Date.now().toString(36)}${Math.random().toString(36).slice(2)}`;
}

export function buildGoogleAuthUrl({
  clientId,
  redirectUri,
  state,
  nonce,
  locale = 'vi',
}) {
  const url = new URL('https://accounts.google.com/o/oauth2/v2/auth');
  url.searchParams.set('client_id', clientId);
  url.searchParams.set('redirect_uri', redirectUri);
  url.searchParams.set('response_type', 'id_token');
  url.searchParams.set('scope', 'openid email profile');
  url.searchParams.set('nonce', nonce);
  url.searchParams.set('state', state);
  url.searchParams.set('prompt', 'select_account');
  if (locale) {
    url.searchParams.set('hl', locale);
  }
  return url.toString();
}

export function saveGoogleOAuthState(payload, storage = globalThis.sessionStorage) {
  storage?.setItem(GOOGLE_OAUTH_STATE_KEY, JSON.stringify(payload));
}

export function consumeGoogleOAuthState(storage = globalThis.sessionStorage) {
  if (!storage) return null;
  const raw = storage.getItem(GOOGLE_OAUTH_STATE_KEY);
  storage.removeItem(GOOGLE_OAUTH_STATE_KEY);
  if (!raw) return null;
  try {
    const parsed = JSON.parse(raw);
    return parsed && typeof parsed === 'object' ? parsed : null;
  } catch {
    return null;
  }
}

export function parseGoogleCallbackParams({ hash = '', search = '' } = {}) {
  const hashParams = new URLSearchParams(hash.startsWith('#') ? hash.slice(1) : hash);
  const queryParams = new URLSearchParams(search.startsWith('?') ? search.slice(1) : search);
  return {
    idToken: hashParams.get('id_token') || queryParams.get('id_token') || '',
    state: hashParams.get('state') || queryParams.get('state') || '',
    error: hashParams.get('error') || queryParams.get('error') || '',
    errorDescription:
      hashParams.get('error_description') || queryParams.get('error_description') || '',
  };
}

export function decodeJwtPayload(token) {
  if (typeof token !== 'string') return null;
  const parts = token.split('.');
  if (parts.length !== 3 || !parts[1]) return null;
  try {
    const base64 = parts[1].replace(/-/g, '+').replace(/_/g, '/');
    const padded = base64.padEnd(base64.length + ((4 - (base64.length % 4)) % 4), '=');
    const binary = globalThis.atob(padded);
    const bytes = Uint8Array.from(binary, (c) => c.charCodeAt(0));
    const json = new TextDecoder().decode(bytes);
    const parsed = JSON.parse(json);
    return parsed && typeof parsed === 'object' ? parsed : null;
  } catch {
    return null;
  }
}

export function validateGoogleCallback({ hash = '', search = '' }, savedState, now = Date.now()) {
  const params = parseGoogleCallbackParams({ hash, search });
  const fallbackMode = savedState?.mode === 'register' ? 'register' : 'login';

  if (params.error) {
    if (params.error === 'access_denied') {
      return {
        ok: false,
        cancelled: true,
        mode: fallbackMode,
        returnUrl: safeReturnUrl(savedState?.returnUrl),
        message: '',
      };
    }
    return {
      ok: false,
      cancelled: false,
      mode: fallbackMode,
      returnUrl: safeReturnUrl(savedState?.returnUrl),
      message: 'Đăng nhập bằng Google không thành công. Vui lòng thử lại hoặc dùng email và mật khẩu.',
    };
  }

  if (!savedState || !savedState.state || !savedState.nonce) {
    return {
      ok: false,
      cancelled: false,
      mode: fallbackMode,
      returnUrl: null,
      message: 'Phiên xác thực Google đã hết hạn hoặc không hợp lệ. Vui lòng thử lại.',
    };
  }

  if (typeof savedState.createdAt === 'number' && now - savedState.createdAt > GOOGLE_OAUTH_STATE_TTL_MS) {
    return {
      ok: false,
      cancelled: false,
      mode: fallbackMode,
      returnUrl: safeReturnUrl(savedState.returnUrl),
      message: 'Phiên xác thực Google đã hết hạn. Vui lòng thử lại.',
    };
  }

  if (!params.state || params.state !== savedState.state) {
    return {
      ok: false,
      cancelled: false,
      mode: fallbackMode,
      returnUrl: safeReturnUrl(savedState.returnUrl),
      message: 'Không thể xác minh trạng thái đăng nhập Google. Vui lòng thử lại.',
    };
  }

  if (!params.idToken) {
    return {
      ok: false,
      cancelled: false,
      mode: fallbackMode,
      returnUrl: safeReturnUrl(savedState.returnUrl),
      message: 'Không nhận được mã xác thực từ Google. Vui lòng thử lại.',
    };
  }

  const jwtPayload = decodeJwtPayload(params.idToken);
  if (!jwtPayload || jwtPayload.nonce !== savedState.nonce) {
    return {
      ok: false,
      cancelled: false,
      mode: fallbackMode,
      returnUrl: safeReturnUrl(savedState.returnUrl),
      message: 'Mã xác thực Google không khớp phiên hiện tại. Vui lòng thử lại.',
    };
  }

  return {
    ok: true,
    idToken: params.idToken,
    savedState: {
      mode: fallbackMode,
      role: savedState.role || undefined,
      rememberMe: savedState.rememberMe !== false,
      returnUrl: safeReturnUrl(savedState.returnUrl),
    },
  };
}

export function startGoogleOAuthRedirect({
  clientId,
  mode = 'login',
  role,
  rememberMe = true,
  returnUrl = null,
}) {
  const state = generateRandomToken();
  const nonce = generateRandomToken();
  const redirectUri = `${window.location.origin}${GOOGLE_OAUTH_CALLBACK_PATH}`;

  saveGoogleOAuthState({
    state,
    nonce,
    mode: mode === 'register' ? 'register' : 'login',
    role: mode === 'register' ? role : undefined,
    rememberMe: Boolean(rememberMe),
    returnUrl: safeReturnUrl(returnUrl),
    createdAt: Date.now(),
  });

  const authUrl = buildGoogleAuthUrl({
    clientId,
    redirectUri,
    state,
    nonce,
    locale: 'vi',
  });
  window.location.assign(authUrl);
}
