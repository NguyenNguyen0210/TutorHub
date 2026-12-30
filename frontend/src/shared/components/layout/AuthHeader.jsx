import React from 'react';
import { Link, useLocation } from 'react-router-dom';
import { getAuthReturnUrl } from '@/shared/utils/authRedirect';
import Logo from '@/shared/components/ui/Logo';
import Icon from '@/shared/components/ui/Icon';

export default function AuthHeader({ mode = 'login', showAction = true }) {
  const isLogin = mode === 'login';
  const location = useLocation();

  return (
    <header className="w-full max-w-[1360px] h-14 sm:h-16 mx-auto px-4 sm:px-10 flex items-center justify-between gap-3">
      {/* Left: Brand Logo + Subtle Marketplace Exit Link */}
      <div className="flex items-center">
        <Link to="/" className="inline-flex items-center group" aria-label="TutorHub — trang chủ">
          <Logo variant="horizontal" size={32} showSubtitle={false} />
        </Link>

        <Link
          to="/"
          className="hidden sm:inline-flex items-center gap-1.5 text-[13px] font-medium text-fg-secondary hover:text-brand-primary-600 transition-colors ml-6 pl-6 border-l border-border"
        >
          <Icon name="arrow_back" size="xs" />
          <span>Khám phá gia sư</span>
        </Link>
      </div>

      {/* Right: Mobile home link & Auth Flow Switch Action */}
      <div className="flex items-center gap-3 text-[13px] sm:text-[13.5px] text-fg-secondary font-medium">
        <Link
          to="/"
          className="inline-flex min-h-10 items-center text-[13px] font-medium text-fg-secondary hover:text-brand-primary-600 transition-colors sm:hidden"
        >
          Về trang chủ
        </Link>
        {showAction && !isLogin && (
          <div>
            <span className="hidden sm:inline">Đã có tài khoản?</span>{' '}
            <Link
              to="/auth/login"
              state={{ returnUrl: getAuthReturnUrl(location) }}
              className="text-brand-primary-600 font-semibold hover:underline transition-colors ml-1"
            >
              Đăng nhập ngay
            </Link>
          </div>
        )}
      </div>
    </header>
  );
}
