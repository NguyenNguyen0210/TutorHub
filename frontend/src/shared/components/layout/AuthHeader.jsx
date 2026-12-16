import React from 'react';
import { Link, useLocation } from 'react-router-dom';
import { getAuthReturnUrl } from '@/shared/utils/authRedirect';
import Logo from '@/shared/components/ui/Logo';
import Icon from '@/shared/components/ui/Icon';

export default function AuthHeader({ mode = 'login', showAction = true }) {
  const isLogin = mode === 'login';
  const location = useLocation();

  return (
    <header className="w-full max-w-[1360px] h-16 mx-auto px-6 sm:px-10 flex items-center justify-between">
      {/* Left: Brand Logo + Subtle Marketplace Exit Link */}
      <div className="flex items-center">
        <Link to="/" className="inline-flex items-center group" aria-label="TutorHub — trang chủ">
          <Logo variant="horizontal" size={34} showSubtitle={false} />
        </Link>

        <Link
          to="/"
          className="hidden sm:inline-flex items-center gap-1.5 text-[13px] font-medium text-neutral-500 hover:text-brand-primary-600 transition-colors ml-6 pl-6 border-l border-border"
        >
          <Icon name="arrow_back" size="xs" />
          <span>Khám phá gia sư</span>
        </Link>
      </div>

      {/* Right: Auth Flow Switch Action */}
      {showAction && (
        <div className="text-[13px] sm:text-[13.5px] text-fg-secondary font-medium">
          {!isLogin && (
            <>
              <span className="hidden sm:inline">Đã có tài khoản?</span>{' '}
              <Link
                to="/auth/login"
                state={{ returnUrl: getAuthReturnUrl(location) }}
                className="text-brand-primary-600 font-semibold hover:underline transition-colors ml-1"
              >
                Đăng nhập ngay
              </Link>
            </>
          )}
        </div>
      )}
    </header>
  );
}
