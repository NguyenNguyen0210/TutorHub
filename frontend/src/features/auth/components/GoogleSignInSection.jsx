import React from 'react';
import { startGoogleOAuthRedirect } from '@/features/auth/utils/googleOAuthRedirect';
import { GOOGLE_CLIENT_ID } from '@/shared/config/constants';

function GoogleLogo() {
  return (
    <svg width="18" height="18" viewBox="0 0 18 18" aria-hidden="true" className="shrink-0">
      <path
        fill="#4285F4"
        d="M17.64 9.205c0-.639-.057-1.252-.164-1.841H9v3.481h4.844a4.14 4.14 0 0 1-1.796 2.716v2.259h2.908c1.702-1.567 2.684-3.875 2.684-6.615z"
      />
      <path
        fill="#34A853"
        d="M9 18c2.43 0 4.467-.806 5.956-2.18l-2.908-2.259c-.806.54-1.837.86-3.048.86-2.344 0-4.328-1.584-5.036-3.711H.957v2.332A8.997 8.997 0 0 0 9 18z"
      />
      <path
        fill="#FBBC05"
        d="M3.964 10.71A5.41 5.41 0 0 1 3.682 9c0-.593.102-1.17.282-1.71V4.958H.957A8.996 8.996 0 0 0 0 9c0 1.452.348 2.827.957 4.042l3.007-2.332z"
      />
      <path
        fill="#EA4335"
        d="M9 3.58c1.321 0 2.508.454 3.44 1.345l2.582-2.58C13.463.891 11.426 0 9 0A8.997 8.997 0 0 0 .957 4.958L3.964 7.29C4.672 5.163 6.656 3.58 9 3.58z"
      />
    </svg>
  );
}

export default function GoogleSignInSection({
  mode = 'login',
  role,
  rememberMe = true,
  returnUrl = null,
  disabled = false,
  disabledHint = '',
  onDisabledClick,
  onError,
}) {
  if (!GOOGLE_CLIENT_ID) {
    return null;
  }

  const handleClick = () => {
    if (disabled) {
      onDisabledClick?.();
      return;
    }
    onError?.('');
    try {
      startGoogleOAuthRedirect({
        clientId: GOOGLE_CLIENT_ID,
        mode,
        role,
        rememberMe,
        returnUrl,
      });
    } catch {
      onError?.('Không thể chuyển sang trang đăng nhập Google. Vui lòng thử lại.');
    }
  };

  return (
    <>
      <div className="relative flex items-center justify-center mt-4">
        <div className="border-t border-border w-full" />
        <span className="absolute bg-white px-2.5 text-[11.5px] text-fg-muted">
          {mode === 'register' ? 'Hoặc đăng ký bằng' : 'Hoặc đăng nhập bằng'}
        </span>
      </div>

      <div className="mt-3.5 flex flex-col items-center">
        <button
          type="button"
          onClick={handleClick}
          aria-disabled={disabled || undefined}
          className={`w-full h-11 rounded-brand-md border border-border bg-white text-[14px] font-medium text-fg flex items-center justify-center gap-2.5 transition-colors ${
            disabled
              ? 'opacity-60 cursor-not-allowed'
              : 'hover:bg-neutral-50 active:bg-neutral-100 cursor-pointer'
          }`}
        >
          <GoogleLogo />
          <span>{mode === 'register' ? 'Đăng ký bằng Google' : 'Đăng nhập bằng Google'}</span>
        </button>
        {disabled && disabledHint && (
          <p className="mt-1.5 text-[11.5px] text-fg-muted text-center">
            {disabledHint}
          </p>
        )}
      </div>
    </>
  );
}
