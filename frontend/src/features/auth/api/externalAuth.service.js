import { api } from '../../../shared/api/api.js';

export const ACCOUNT_LINK_REQUIRED_CODE = 'ACCOUNT_LINK_REQUIRED';

export const externalAuthService = {
  async getGoogleConfig() {
    const res = await api.get('/auth/google/config', { errorPresentation: 'silent' });
    return {
      enabled: Boolean(res?.enabled && res?.clientId),
      clientId: res?.clientId || null,
    };
  },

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
