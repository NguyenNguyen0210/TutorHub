import React, { useEffect, useState } from 'react';
import { GoogleLogin, GoogleOAuthProvider } from '@react-oauth/google';
import { Lock } from 'lucide-react';
import {
  ACCOUNT_LINK_REQUIRED_CODE,
  externalAuthService,
} from '@/features/auth/api/externalAuth.service';
import { useAuthStore } from '@/features/auth/store/authStore';
import { useToast } from '@/shared/components/ui/Toast';
import { userFacingError } from '@/shared/utils/userFacingError';

function isAccountLinkRequiredError(err) {
  if (err?.status !== 409) return false;
  const candidates = [err?.message, ...(Array.isArray(err?.errors) ? err.errors : [])];
  return candidates.some(
    (entry) => typeof entry === 'string' && entry.includes(ACCOUNT_LINK_REQUIRED_CODE)
  );
}

export default function GoogleSignInSection({
  mode = 'login',
  role,
  disabled = false,
  onError,
}) {
  const toast = useToast();
  const { loginWithExternal } = useAuthStore();
  const [config, setConfig] = useState({ loaded: false, enabled: false, clientId: null });
  const [submitting, setSubmitting] = useState(false);
  const [pendingIdToken, setPendingIdToken] = useState('');
  const [linkPassword, setLinkPassword] = useState('');
  const [linkError, setLinkError] = useState('');

  useEffect(() => {
    let active = true;
    externalAuthService
      .getGoogleConfig()
      .then((res) => {
        if (active) {
          setConfig({ loaded: true, enabled: res.enabled, clientId: res.clientId });
        }
      })
      .catch(() => {
        if (active) {
          setConfig({ loaded: true, enabled: false, clientId: null });
        }
      });
    return () => {
      active = false;
    };
  }, []);

  if (!config.loaded || !config.enabled || !config.clientId) {
    return null;
  }

  const handleCredentialSuccess = async (credentialResponse) => {
    const idToken = credentialResponse?.credential;
    if (!idToken || disabled || submitting) return;

    setSubmitting(true);
    setLinkError('');
    onError?.('');

    try {
      const authResponse = await externalAuthService.loginWithGoogle(
        idToken,
        mode === 'register' ? role : undefined
      );
      const { user } = await loginWithExternal(authResponse);
      toast.success(`Đăng nhập thành công! Chào mừng ${user.fullName || user.email}.`);
    } catch (err) {
      if (isAccountLinkRequiredError(err)) {
        // Keep the Google ID Token in memory only while the user verifies local ownership.
        setPendingIdToken(idToken);
        setLinkPassword('');
        setLinkError('');
        return;
      }
      onError?.(
        userFacingError(
          err,
          'Không thể đăng nhập bằng Google. Vui lòng thử lại hoặc dùng email và mật khẩu.'
        )
      );
    } finally {
      setSubmitting(false);
    }
  };

  const handleLinkSubmit = async (e) => {
    e.preventDefault();
    if (!pendingIdToken || submitting) return;
    if (!linkPassword) {
      setLinkError('Vui lòng nhập mật khẩu tài khoản TutorHub của bạn.');
      return;
    }

    setSubmitting(true);
    setLinkError('');
    try {
      const authResponse = await externalAuthService.linkGoogleAccount(
        pendingIdToken,
        linkPassword
      );
      setPendingIdToken('');
      setLinkPassword('');
      const { user } = await loginWithExternal(authResponse);
      toast.success(`Đã liên kết Google thành công! Chào mừng ${user.fullName || user.email}.`);
    } catch (err) {
      setLinkError(
        userFacingError(err, 'Không thể liên kết tài khoản Google. Vui lòng kiểm tra lại mật khẩu.')
      );
    } finally {
      setSubmitting(false);
    }
  };

  const handleCancelLink = () => {
    setPendingIdToken('');
    setLinkPassword('');
    setLinkError('');
  };

  return (
    <GoogleOAuthProvider clientId={config.clientId}>
      <div className="relative flex items-center justify-center mt-4">
        <div className="border-t border-border w-full" />
        <span className="absolute bg-white px-2.5 text-[11.5px] text-fg-muted">
          {mode === 'register' ? 'Hoặc đăng ký bằng' : 'Hoặc đăng nhập bằng'}
        </span>
      </div>

      {pendingIdToken ? (
        <form
          onSubmit={handleLinkSubmit}
          className="mt-3.5 p-3.5 rounded-brand-md border border-brand-primary-200 bg-brand-primary-50/40 space-y-2.5"
        >
          <p className="text-[12.5px] text-fg leading-snug">
            Email Google này đã có tài khoản TutorHub. Nhập mật khẩu tài khoản hiện có để xác minh và liên kết với Google:
          </p>
          {linkError && (
            <p className="text-[12px] text-red-600 font-medium" role="alert">
              {linkError}
            </p>
          )}
          <div className="relative">
            <Lock className="w-4 h-4 text-fg-muted absolute left-3 top-1/2 -translate-y-1/2 pointer-events-none" />
            <input
              type="password"
              value={linkPassword}
              onChange={(e) => setLinkPassword(e.target.value)}
              placeholder="Mật khẩu tài khoản TutorHub"
              autoComplete="current-password"
              disabled={submitting}
              className="w-full h-10 pl-9 pr-3 rounded-brand-md border border-border bg-white text-[13px] text-fg focus:outline-none focus:ring-2 focus:ring-brand-primary-500/20 focus:border-brand-primary-500"
            />
          </div>
          <div className="flex items-center gap-2">
            <button
              type="submit"
              disabled={submitting}
              className="flex-1 h-9 rounded-brand-md bg-brand-primary-600 hover:bg-brand-primary-700 disabled:opacity-60 text-white text-[13px] font-semibold transition-colors cursor-pointer"
            >
              {submitting ? 'Đang xác minh…' : 'Xác minh & liên kết'}
            </button>
            <button
              type="button"
              onClick={handleCancelLink}
              disabled={submitting}
              className="h-9 px-3 rounded-brand-md border border-border bg-white hover:bg-neutral-50 text-[12.5px] font-medium text-fg-secondary cursor-pointer"
            >
              Hủy
            </button>
          </div>
        </form>
      ) : (
        <div className="mt-3.5 flex justify-center">
          <div className={disabled || submitting ? 'opacity-60 pointer-events-none' : ''}>
            <GoogleLogin
              onSuccess={handleCredentialSuccess}
              onError={() =>
                onError?.(
                  'Đăng nhập bằng Google không thành công. Vui lòng thử lại hoặc dùng email và mật khẩu.'
                )
              }
              text={mode === 'register' ? 'signup_with' : 'signin_with'}
              shape="rectangular"
              size="large"
              width="340"
              locale="vi"
            />
          </div>
        </div>
      )}
    </GoogleOAuthProvider>
  );
}
