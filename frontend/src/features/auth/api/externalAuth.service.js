import { api } from '../../../shared/api/api.js';

export const ACCOUNT_LINK_REQUIRED_CODE = 'ACCOUNT_LINK_REQUIRED';
export const GOOGLE_REGISTRATION_REQUIRED_CODE = 'GOOGLE_REGISTRATION_REQUIRED';

export function getGoogleAuthConflictAction(err) {
  if (err?.status !== 409) return null;
  const candidates = [err?.message, ...(Array.isArray(err?.errors) ? err.errors : [])];
  if (candidates.some((entry) => typeof entry === 'string' && entry.includes(ACCOUNT_LINK_REQUIRED_CODE))) {
    return 'link';
  }
  if (candidates.some((entry) => typeof entry === 'string' && entry.includes(GOOGLE_REGISTRATION_REQUIRED_CODE))) {
    return 'register';
  }
  return null;
}

export const externalAuthService = {
  async loginWithGoogle(idToken, role) {
    if (!idToken) {
      throw new Error('Không nhận được mã xác thực từ Google.');
    }
    const payload = role ? { idToken, role } : { idToken };
    const res = await api.post('/auth/google', payload, { errorPresentation: 'local' });
    if (!res?.accessToken || !res?.user) {
      throw new Error('Phản hồi đăng nhập không hợp lệ từ máy chủ.');
    }
    return res;
  },

  async linkGoogleAccount(idToken, password) {
    if (!idToken || !password) {
      throw new Error('Vui lòng nhập mật khẩu tài khoản TutorHub để liên kết.');
    }
    const res = await api.post(
      '/auth/google/link',
      { idToken, password },
      { errorPresentation: 'local' }
    );
    if (!res?.accessToken || !res?.user) {
      throw new Error('Phản hồi liên kết tài khoản không hợp lệ từ máy chủ.');
    }
    return res;
  },
};

export default externalAuthService;
