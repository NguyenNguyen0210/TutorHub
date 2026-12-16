import { create } from 'zustand';
import api from '../../../shared/api/api.js';
import { clearAuthStorage, loadPersistedAuth, persistLogin, updatePersistedUser } from './authPersistence.js';
import { resolveSessionRevalidation } from './authSession.js';

const {
  user: savedUser,
  accessToken: savedToken,
  refreshToken: savedRefreshToken,
  rememberMe: savedRememberMe,
} = loadPersistedAuth();

export const useAuthStore = create((set, get) => ({
  user: savedUser,
  accessToken: savedToken,
  refreshToken: savedRefreshToken,
  rememberMe: savedRememberMe,
  role: savedUser?.role || null,
  isAuthenticated: !!(savedUser && savedToken),

  login: (userData, tokens, rememberMe = true) => {
    persistLogin(userData, tokens, rememberMe);
    set({
      user: userData,
      accessToken: tokens.accessToken,
      refreshToken: tokens.refreshToken || get().refreshToken,
      rememberMe,
      role: userData.role,
      isAuthenticated: true,
    });
  },

  logout: async () => {
    const refreshToken = get().refreshToken;
    clearAuthStorage();
    set({
      user: null,
      accessToken: null,
      refreshToken: null,
      rememberMe: false,
      role: null,
      isAuthenticated: false,
    });
    try {
      if (refreshToken) {
        await api.post('/auth/logout', { refreshToken }, { errorPresentation: 'local' });
      }
    } catch {
      // Silent error on logout
    }
  },

  // Login via real backend API
  loginWithCredentials: async (email, password, rememberMe = true) => {
    const res = await api.post('/auth/login', { email, password }, { errorPresentation: 'inline' });

    if (res && res.accessToken) {
      const u = res.user;
      const mappedUser = {
        id: u.id,
        name: u.fullName || u.email,
        fullName: u.fullName || u.email,
        email: u.email,
        role: u.role,
        phone: u.phone || null,
        avatarUrl: u.avatarUrl || null,
        idProfile: u.idProfile || null,
        tutorProfileId: u.role === 'Tutor' ? (u.idProfile || null) : null,
      };
      get().login(
        mappedUser,
        {
          accessToken: res.accessToken,
          refreshToken: res.refreshToken,
        },
        rememberMe
      );
      return { success: true, user: mappedUser };
    }

    throw new Error('Phản hồi đăng nhập không hợp lệ từ máy chủ.');
  },

  // Login via Google OAuth callback - AuthResponseDto shape == login response
  loginWithExternal: async (authResponse) => {
    const u = authResponse?.user;
    if (!authResponse?.accessToken || !u) {
      throw new Error('Phản hồi đăng nhập không hợp lệ từ máy chủ.');
    }
    const mappedUser = {
      id: u.id,
      name: u.fullName || u.email,
      fullName: u.fullName || u.email,
      email: u.email,
      role: u.role,
      phone: u.phone || null,
      avatarUrl: u.avatarUrl || null,
      idProfile: u.idProfile || null,
      tutorProfileId: u.role === 'Tutor' ? (u.idProfile || null) : null,
    };
    get().login(mappedUser, {
      accessToken: authResponse.accessToken,
      refreshToken: authResponse.refreshToken,
    });
    return { success: true, user: mappedUser };
  },

  // Revalidate session from server on app boot — detect bans, suspensions, role changes.
  revalidateSession: async () => {
    const token = get().accessToken;
    const userAtStart = get().user;
    if (!token || !userAtStart) return;
    try {
      const serverUser = await api.get('/auth/me');
      const result = resolveSessionRevalidation({
        userAtStart,
        currentUser: get().user,
        serverUser,
      });

      if (result.action === 'ignore') return;
      if (result.action === 'logout') {
        get().logout();
        return;
      }

      updatePersistedUser(result.user);
      set({ user: result.user, role: result.user.role });
    } catch {
      // Network error or 401 — silent fail, interceptor handles refresh/logout
    }
  },

  // Register via real backend API
  registerWithCredentials: async (email, password, fullName, phone, role = 'Student') => {
    const res = await api.post('/auth/register', { email, password, fullName, phone, role }, { errorPresentation: 'inline' });

    if (res && res.userId) {
      // Registration does not create a session; the user signs in explicitly.
      return res;
    }

    throw new Error('Phản hồi đăng ký không hợp lệ từ máy chủ.');
  },
}));
