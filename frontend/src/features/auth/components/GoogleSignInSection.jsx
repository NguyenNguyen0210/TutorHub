import React, { useState } from 'react';
import { Link } from 'react-router-dom';
import { GoogleLogin, GoogleOAuthProvider } from '@react-oauth/google';
import { GraduationCap, Lock, User } from 'lucide-react';
import {
  externalAuthService,
  getGoogleAuthConflictAction,
} from '@/features/auth/api/externalAuth.service';
import { useAuthStore } from '@/features/auth/store/authStore';
import { useToast } from '@/shared/components/ui/Toast';
import { GOOGLE_CLIENT_ID } from '@/shared/config/constants';
import { userFacingError } from '@/shared/utils/userFacingError';

export default function GoogleSignInSection({
  mode = 'login',
  role,
  rememberMe = true,
  disabled = false,
  disabledHint = '',
  onDisabledClick,
  onError,
}) {
  const toast = useToast();
  const { loginWithExternal } = useAuthStore();
  const [submitting, setSubmitting] = useState(false);
  // null | { type: 'link' | 'register', idToken: string }
  const [pendingAction, setPendingAction] = useState(null);
  const [linkPassword, setLinkPassword] = useState('');
  const [registerRole, setRegisterRole] = useState('Student');
  const [registerAgreeTerms, setRegisterAgreeTerms] = useState(false);
  const [stepError, setStepError] = useState('');

  if (!GOOGLE_CLIENT_ID) {
    return null;
  }

  const handleCredentialSuccess = async (credentialResponse) => {
    const idToken = credentialResponse?.credential;
    if (!idToken || disabled || submitting) return;

    setSubmitting(true);
    setStepError('');
    onError?.('');

    try {
      const authResponse = await externalAuthService.loginWithGoogle(
        idToken,
        mode === 'register' ? role : undefined
      );
      const { user } = await loginWithExternal(authResponse, rememberMe);
      toast.success(`Đăng nhập thành công! Chào mừng ${user.fullName || user.email}.`);
    } catch (err) {
      const conflictAction = getGoogleAuthConflictAction(err);
      if (conflictAction === 'link') {
        // Keep the Google ID Token in memory only while the user verifies local ownership.
        setPendingAction({ type: 'link', idToken });
        setLinkPassword('');
        setStepError('');
        return;
      }
      if (conflictAction === 'register') {
        setPendingAction({ type: 'register', idToken });
        setRegisterRole('Student');
        setRegisterAgreeTerms(false);
        setStepError('');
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
    if (pendingAction?.type !== 'link' || submitting) return;
    if (!linkPassword) {
      setStepError('Vui lòng nhập mật khẩu tài khoản TutorHub của bạn.');
      return;
    }

    setSubmitting(true);
    setStepError('');
    try {
      const authResponse = await externalAuthService.linkGoogleAccount(
        pendingAction.idToken,
        linkPassword
      );
      setPendingAction(null);
      setLinkPassword('');
      const { user } = await loginWithExternal(authResponse, rememberMe);
      toast.success(`Đã liên kết Google thành công! Chào mừng ${user.fullName || user.email}.`);
    } catch (err) {
      setStepError(
        userFacingError(err, 'Không thể liên kết tài khoản Google. Vui lòng kiểm tra lại mật khẩu.')
      );
    } finally {
      setSubmitting(false);
    }
  };

  const handleCompleteRegisterSubmit = async (e) => {
    e.preventDefault();
    if (pendingAction?.type !== 'register' || submitting) return;
    if (!registerAgreeTerms) {
      setStepError('Vui lòng đồng ý với Điều khoản sử dụng và Chính sách bảo mật của TutorHub.');
      return;
    }

    setSubmitting(true);
    setStepError('');
    try {
      const authResponse = await externalAuthService.loginWithGoogle(
        pendingAction.idToken,
        registerRole
      );
      setPendingAction(null);
      setRegisterAgreeTerms(false);
      const { user } = await loginWithExternal(authResponse, rememberMe);
      toast.success(`Đăng ký thành công! Chào mừng ${user.fullName || user.email}.`);
    } catch (err) {
      const conflictAction = getGoogleAuthConflictAction(err);
      if (conflictAction === 'link') {
        setPendingAction({ type: 'link', idToken: pendingAction.idToken });
        setLinkPassword('');
        setStepError('');
        return;
      }
      setStepError(
        userFacingError(err, 'Không thể hoàn tất đăng ký bằng Google. Vui lòng thử lại.')
      );
    } finally {
      setSubmitting(false);
    }
  };

  const handleCancelPending = () => {
    setPendingAction(null);
    setLinkPassword('');
    setRegisterAgreeTerms(false);
    setStepError('');
  };

  return (
    <GoogleOAuthProvider clientId={GOOGLE_CLIENT_ID}>
      <div className="relative flex items-center justify-center mt-4">
        <div className="border-t border-border w-full" />
        <span className="absolute bg-white px-2.5 text-[11.5px] text-fg-muted">
          {mode === 'register' ? 'Hoặc đăng ký bằng' : 'Hoặc đăng nhập bằng'}
        </span>
      </div>

      {pendingAction?.type === 'link' ? (
        <form
          onSubmit={handleLinkSubmit}
          className="mt-3.5 p-3.5 rounded-brand-md border border-brand-primary-200 bg-brand-primary-50/40 space-y-2.5"
        >
          <p className="text-[12.5px] text-fg leading-snug">
            Email Google này đã có tài khoản TutorHub. Nhập mật khẩu tài khoản hiện có để xác minh và liên kết với Google:
          </p>
          {stepError && (
            <p className="text-[12px] text-red-600 font-medium" role="alert">
              {stepError}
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
              onClick={handleCancelPending}
              disabled={submitting}
              className="h-9 px-3 rounded-brand-md border border-border bg-white hover:bg-neutral-50 text-[12.5px] font-medium text-fg-secondary cursor-pointer"
            >
              Hủy
            </button>
          </div>
        </form>
      ) : pendingAction?.type === 'register' ? (
        <form
          onSubmit={handleCompleteRegisterSubmit}
          className="mt-3.5 p-3.5 rounded-brand-md border border-brand-primary-200 bg-brand-primary-50/40 space-y-3 text-left"
        >
          <p className="text-[12.5px] text-fg leading-snug">
            Tài khoản Google này chưa có trên TutorHub. Chọn vai trò để tạo tài khoản mới:
          </p>
          <div className="grid grid-cols-2 gap-2" role="radiogroup" aria-label="Chọn vai trò đăng ký">
            <button
              type="button"
              role="radio"
              aria-checked={registerRole === 'Student'}
              disabled={submitting}
              onClick={() => setRegisterRole('Student')}
              className={`flex items-center justify-center gap-1.5 h-9 rounded-brand-md border text-[12.5px] font-semibold transition-colors cursor-pointer ${
                registerRole === 'Student'
                  ? 'border-brand-primary-600 bg-brand-primary-50 text-brand-primary-700'
                  : 'border-border bg-white text-fg-secondary hover:bg-neutral-50'
              }`}
            >
              <User className="w-3.5 h-3.5" />
              <span>Học viên</span>
            </button>
            <button
              type="button"
              role="radio"
              aria-checked={registerRole === 'Tutor'}
              disabled={submitting}
              onClick={() => setRegisterRole('Tutor')}
              className={`flex items-center justify-center gap-1.5 h-9 rounded-brand-md border text-[12.5px] font-semibold transition-colors cursor-pointer ${
                registerRole === 'Tutor'
                  ? 'border-brand-primary-600 bg-brand-primary-50 text-brand-primary-700'
                  : 'border-border bg-white text-fg-secondary hover:bg-neutral-50'
              }`}
            >
              <GraduationCap className="w-3.5 h-3.5" />
              <span>Gia sư</span>
            </button>
          </div>
          <label className="flex items-start gap-2 cursor-pointer select-none text-[12px] text-fg-secondary">
            <input
              type="checkbox"
              checked={registerAgreeTerms}
              disabled={submitting}
              onChange={(e) => {
                setRegisterAgreeTerms(e.target.checked);
                if (e.target.checked) setStepError('');
              }}
              className="w-4 h-4 mt-0.5 rounded text-brand-primary-600 focus:ring-brand-primary-600 border-neutral-300 cursor-pointer shrink-0"
            />
            <span className="leading-relaxed">
              Tôi đồng ý với{' '}
              <Link to="/terms" className="text-brand-primary-600 font-medium hover:underline">
                Điều khoản sử dụng
              </Link>{' '}
              và{' '}
              <Link to="/privacy" className="text-brand-primary-600 font-medium hover:underline">
                Chính sách bảo mật
              </Link>{' '}
              của TutorHub.
            </span>
          </label>
          {stepError && (
            <p className="text-[12px] text-red-600 font-medium" role="alert">
              {stepError}
            </p>
          )}
          <div className="flex items-center gap-2">
            <button
              type="submit"
              disabled={submitting}
              className="flex-1 h-9 rounded-brand-md bg-brand-primary-600 hover:bg-brand-primary-700 disabled:opacity-60 text-white text-[13px] font-semibold transition-colors cursor-pointer"
            >
              {submitting ? 'Đang tạo tài khoản…' : 'Hoàn tất đăng ký'}
            </button>
            <button
              type="button"
              onClick={handleCancelPending}
              disabled={submitting}
              className="h-9 px-3 rounded-brand-md border border-border bg-white hover:bg-neutral-50 text-[12.5px] font-medium text-fg-secondary cursor-pointer"
            >
              Hủy
            </button>
          </div>
        </form>
      ) : (
        <div className="mt-3.5 flex flex-col items-center">
          <div className="relative">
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
            {disabled && !submitting && onDisabledClick && (
              <button
                type="button"
                onClick={onDisabledClick}
                aria-label={disabledHint || 'Vui lòng hoàn tất yêu cầu trước khi tiếp tục bằng Google'}
                className="absolute inset-0 z-10 cursor-not-allowed bg-transparent"
              />
            )}
          </div>
          {disabled && !submitting && disabledHint && (
            <p className="mt-1.5 text-[11.5px] text-fg-muted text-center">
              {disabledHint}
            </p>
          )}
        </div>
      )}
    </GoogleOAuthProvider>
  );
}
