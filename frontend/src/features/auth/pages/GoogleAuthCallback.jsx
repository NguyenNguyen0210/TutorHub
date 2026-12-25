import React, { useEffect, useState } from 'react';
import { Link, useNavigate } from 'react-router-dom';
import { AlertCircle, GraduationCap, Lock, User } from 'lucide-react';
import AuthHeader from '@/shared/components/layout/AuthHeader';
import {
  externalAuthService,
  getGoogleAuthConflictAction,
} from '@/features/auth/api/externalAuth.service';
import { useAuthStore } from '@/features/auth/store/authStore';
import {
  GOOGLE_OAUTH_CALLBACK_PATH,
  consumeGoogleOAuthState,
  validateGoogleCallback,
} from '@/features/auth/utils/googleOAuthRedirect';
import { useToast } from '@/shared/components/ui/Toast';
import { userFacingError } from '@/shared/utils/userFacingError';

// Module-level short-lived handoff so React 18 StrictMode double-mount in dev
// never loses the already-stripped URL hash/sessionStorage or sends duplicate POSTs.
let lastCapturedCallback = null;
const inFlightLoginByToken = new Map();

function captureCallbackOnce() {
  const hash = window.location.hash || '';
  const search = window.location.search || '';
  if (hash || search) {
    const savedState = consumeGoogleOAuthState();
    const result = validateGoogleCallback({ hash, search }, savedState);
    lastCapturedCallback = { ts: Date.now(), result };
    window.history.replaceState(null, '', GOOGLE_OAUTH_CALLBACK_PATH);
    return result;
  }

  if (lastCapturedCallback && Date.now() - lastCapturedCallback.ts < 5000) {
    return lastCapturedCallback.result;
  }

  return validateGoogleCallback({ hash: '', search: '' }, null);
}

function getOrStartGoogleLogin(idToken, role) {
  let promise = inFlightLoginByToken.get(idToken);
  if (!promise) {
    promise = externalAuthService.loginWithGoogle(idToken, role);
    inFlightLoginByToken.set(idToken, promise);
  }
  return promise;
}

export default function GoogleAuthCallback() {
  const navigate = useNavigate();
  const toast = useToast();
  const { loginWithExternal } = useAuthStore();

  const [callbackData] = useState(() => captureCallbackOnce());
  const [status, setStatus] = useState(callbackData.ok ? 'loading' : 'error');
  const [errorMessage, setErrorMessage] = useState(callbackData.ok ? '' : callbackData.message);
  // null | { type: 'link' | 'register', idToken: string }
  const [pendingAction, setPendingAction] = useState(null);
  const [linkPassword, setLinkPassword] = useState('');
  const [registerRole, setRegisterRole] = useState('Student');
  const [registerAgreeTerms, setRegisterAgreeTerms] = useState(false);
  const [stepError, setStepError] = useState('');
  const [submitting, setSubmitting] = useState(false);

  const mode = callbackData.ok ? callbackData.savedState.mode : callbackData.mode;
  const rememberMe = callbackData.ok ? callbackData.savedState.rememberMe : true;
  const returnUrl = callbackData.ok ? callbackData.savedState.returnUrl : callbackData.returnUrl;
  const backPath = mode === 'register' ? '/auth/register' : '/auth/login';
  const backState = returnUrl ? { returnUrl } : undefined;

  useEffect(() => {
    if (!callbackData.ok) {
      if (callbackData.cancelled) {
        navigate(backPath, { replace: true, state: returnUrl ? { returnUrl } : undefined });
      }
      return undefined;
    }

    // Preserve returnUrl on location.state so GuestGuard redirects to it once authenticated.
    if (returnUrl) {
      navigate(GOOGLE_OAUTH_CALLBACK_PATH, { replace: true, state: { returnUrl } });
    }

    let active = true;
    const { idToken, savedState } = callbackData;
    const initialRole = savedState.mode === 'register' ? savedState.role : undefined;

    getOrStartGoogleLogin(idToken, initialRole)
      .then(async (authResponse) => {
        inFlightLoginByToken.delete(idToken);
        if (!active) return;
        const { user } = await loginWithExternal(authResponse, savedState.rememberMe);
        toast.success(`Đăng nhập thành công! Chào mừng ${user.fullName || user.email}.`);
      })
      .catch((err) => {
        inFlightLoginByToken.delete(idToken);
        if (!active) return;
        const conflictAction = getGoogleAuthConflictAction(err);
        if (conflictAction === 'link') {
          setPendingAction({ type: 'link', idToken });
          setStatus('action');
          setStepError('');
          return;
        }
        if (conflictAction === 'register') {
          setPendingAction({ type: 'register', idToken });
          setRegisterRole('Student');
          setRegisterAgreeTerms(false);
          setStatus('action');
          setStepError('');
          return;
        }
        setErrorMessage(
          userFacingError(
            err,
            'Không thể đăng nhập bằng Google. Vui lòng thử lại hoặc dùng email và mật khẩu.'
          )
        );
        setStatus('error');
      });

    return () => {
      active = false;
    };
  }, [callbackData, backPath, returnUrl, navigate, loginWithExternal, toast]);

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

  return (
    <div className="min-h-screen flex flex-col bg-canvas text-fg">
      <AuthHeader mode={mode} />

      <main className="flex-1 flex items-center justify-center px-6 py-10">
        <div className="w-full max-w-[460px] bg-white rounded-brand-xl p-7 sm:p-8 border border-neutral-100 shadow-brand-lg">
          {status === 'loading' && (
            <div className="py-8 flex flex-col items-center text-center gap-3" role="status">
              <span
                aria-hidden="true"
                className="w-8 h-8 border-2 border-brand-primary-200 border-t-brand-primary-600 rounded-full animate-spin"
              />
              <h1 className="text-[18px] font-bold text-fg">Đang xác thực với Google…</h1>
              <p className="text-[13px] text-fg-secondary">
                Vui lòng chờ trong giây lát, hệ thống đang chuyển bạn vào TutorHub.
              </p>
            </div>
          )}

          {status === 'action' && pendingAction?.type === 'link' && (
            <form onSubmit={handleLinkSubmit} className="space-y-4">
              <div>
                <h1 className="text-[20px] font-bold text-fg">Xác minh tài khoản TutorHub</h1>
                <p className="mt-1 text-[13px] text-fg-secondary leading-relaxed">
                  Email Google này đã có tài khoản TutorHub. Nhập mật khẩu tài khoản hiện có để xác minh và liên kết với Google:
                </p>
              </div>
              {stepError && (
                <p className="text-[12.5px] text-red-600 font-medium flex items-center gap-1.5" role="alert">
                  <AlertCircle className="w-4 h-4 shrink-0" />
                  <span>{stepError}</span>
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
                  className="w-full h-11 pl-9 pr-3 rounded-brand-md border border-border bg-white text-[13.5px] text-fg focus:outline-none focus:ring-2 focus:ring-brand-primary-500/20 focus:border-brand-primary-500"
                />
              </div>
              <div className="flex items-center gap-2 pt-1">
                <button
                  type="submit"
                  disabled={submitting}
                  className="flex-1 h-10 rounded-brand-md bg-brand-primary-600 hover:bg-brand-primary-700 disabled:opacity-60 text-white text-[13.5px] font-semibold transition-colors cursor-pointer"
                >
                  {submitting ? 'Đang xác minh…' : 'Xác minh & liên kết'}
                </button>
                <Link
                  to={backPath}
                  state={backState}
                  className="inline-flex items-center justify-center h-10 px-4 rounded-brand-md border border-border bg-white hover:bg-neutral-50 text-[13px] font-medium text-fg-secondary"
                >
                  Hủy
                </Link>
              </div>
            </form>
          )}

          {status === 'action' && pendingAction?.type === 'register' && (
            <form onSubmit={handleCompleteRegisterSubmit} className="space-y-4">
              <div>
                <h1 className="text-[20px] font-bold text-fg">Hoàn tất đăng ký bằng Google</h1>
                <p className="mt-1 text-[13px] text-fg-secondary leading-relaxed">
                  Tài khoản Google này chưa có trên TutorHub. Chọn vai trò để tạo tài khoản mới:
                </p>
              </div>
              <div className="grid grid-cols-2 gap-2.5" role="radiogroup" aria-label="Chọn vai trò đăng ký">
                <button
                  type="button"
                  role="radio"
                  aria-checked={registerRole === 'Student'}
                  disabled={submitting}
                  onClick={() => setRegisterRole('Student')}
                  className={`flex items-center justify-center gap-2 h-10 rounded-brand-md border text-[13px] font-semibold transition-colors cursor-pointer ${
                    registerRole === 'Student'
                      ? 'border-brand-primary-600 bg-brand-primary-50 text-brand-primary-700'
                      : 'border-border bg-white text-fg-secondary hover:bg-neutral-50'
                  }`}
                >
                  <User className="w-4 h-4" />
                  <span>Học viên</span>
                </button>
                <button
                  type="button"
                  role="radio"
                  aria-checked={registerRole === 'Tutor'}
                  disabled={submitting}
                  onClick={() => setRegisterRole('Tutor')}
                  className={`flex items-center justify-center gap-2 h-10 rounded-brand-md border text-[13px] font-semibold transition-colors cursor-pointer ${
                    registerRole === 'Tutor'
                      ? 'border-brand-primary-600 bg-brand-primary-50 text-brand-primary-700'
                      : 'border-border bg-white text-fg-secondary hover:bg-neutral-50'
                  }`}
                >
                  <GraduationCap className="w-4 h-4" />
                  <span>Gia sư</span>
                </button>
              </div>
              <label className="flex items-start gap-2.5 cursor-pointer select-none text-[12.5px] text-fg-secondary">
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
                <p className="text-[12.5px] text-red-600 font-medium flex items-center gap-1.5" role="alert">
                  <AlertCircle className="w-4 h-4 shrink-0" />
                  <span>{stepError}</span>
                </p>
              )}
              <div className="flex items-center gap-2 pt-1">
                <button
                  type="submit"
                  disabled={submitting}
                  className="flex-1 h-10 rounded-brand-md bg-brand-primary-600 hover:bg-brand-primary-700 disabled:opacity-60 text-white text-[13.5px] font-semibold transition-colors cursor-pointer"
                >
                  {submitting ? 'Đang tạo tài khoản…' : 'Hoàn tất đăng ký'}
                </button>
                <Link
                  to={backPath}
                  state={backState}
                  className="inline-flex items-center justify-center h-10 px-4 rounded-brand-md border border-border bg-white hover:bg-neutral-50 text-[13px] font-medium text-fg-secondary"
                >
                  Hủy
                </Link>
              </div>
            </form>
          )}

          {status === 'error' && (
            <div className="space-y-4 text-center">
              <div className="mx-auto w-11 h-11 rounded-full bg-danger-subtle text-danger flex items-center justify-center">
                <AlertCircle className="w-5 h-5" />
              </div>
              <div>
                <h1 className="text-[18px] font-bold text-fg">Không thể xác thực Google</h1>
                <p className="mt-1.5 text-[13px] text-fg-secondary leading-relaxed" role="alert">
                  {errorMessage}
                </p>
              </div>
              <div className="flex items-center justify-center gap-2.5 pt-1">
                <Link
                  to={backPath}
                  state={backState}
                  className="inline-flex items-center justify-center h-10 px-5 rounded-brand-md bg-brand-primary-600 hover:bg-brand-primary-700 text-white text-[13.5px] font-semibold transition-colors"
                >
                  {mode === 'register' ? 'Quay lại đăng ký' : 'Quay lại đăng nhập'}
                </Link>
              </div>
            </div>
          )}
        </div>
      </main>
    </div>
  );
}
