import React, { useEffect, useState } from 'react';
import { Navigate, useLocation, useNavigate } from 'react-router-dom';
import ErrorState from '@/shared/components/common/ErrorState';
import { getDashboardPath } from '@/shared/components/layout/navConfig';
import { useAuthStore } from '../../features/auth/store/authStore';
import { getAuthReturnUrl } from '../../shared/utils/authRedirect';
import { getPostAuthDestination } from '../../shared/api/authRedirect.service';
import { useTutorApplication } from '../../features/tutor-applications/hooks/useTutorApplication';

export function RequireAuth({ children }) {
  const { isAuthenticated } = useAuthStore();
  const location = useLocation();

  if (!isAuthenticated) {
    return <Navigate to="/auth/login" state={{ from: location }} replace />;
  }

  return children;
}

export function RequireRole({ allowedRoles, children }) {
  const { role, isAuthenticated } = useAuthStore();
  const location = useLocation();

  if (!isAuthenticated) {
    return <Navigate to="/auth/login" state={{ from: location }} replace />;
  }

  if (!allowedRoles.includes(role)) {
    return (
      <div className="flex min-h-screen items-center bg-background px-4 py-12">
        <ErrorState error={{ status: 403 }} backPath={getDashboardPath(role)} backLabel="Về không gian của tôi" />
      </div>
    );
  }

  return children;
}

/**
 * Pages that create tutor content require an approved application: without one
 * the API answers 403 and no TutorProfile exists yet. Send the tutor to the
 * application page instead of letting them fill a form that cannot be saved.
 */
export function RequireApprovedTutor({ children }) {
  const { user } = useAuthStore();
  const location = useLocation();
  const userId = user?.id ?? user?.userId;
  const enabled = Boolean(userId && user?.role === 'Tutor');
  const { data, isPending, isError } = useTutorApplication(userId, enabled);

  if (!enabled) {
    return <Navigate to="/tutor/application" state={{ from: location }} replace />;
  }

  if (isPending) {
    return <p role="status" className="p-8 text-center text-fg-secondary">Đang kiểm tra hồ sơ gia sư…</p>;
  }

  if (isError) {
    return (
      <div className="flex min-h-[60vh] items-center px-4 py-12">
        <ErrorState error={{ status: 500 }} backPath="/tutor/dashboard" backLabel="Về tổng quan" />
      </div>
    );
  }

  if (data?.status !== 'Approved') {
    return <Navigate to="/tutor/application" state={{ from: location }} replace />;
  }

  return children;
}

export function GuestGuard({ children }) {
  const { isAuthenticated, role } = useAuthStore();
  const location = useLocation();
  const navigate = useNavigate();
  const [redirectError, setRedirectError] = useState(false);
  const returnUrl = getAuthReturnUrl(location);

  useEffect(() => {
    if (!isAuthenticated) return undefined;
    let cancelled = false;
    setRedirectError(false);
    getPostAuthDestination(role, returnUrl).then((destination) => {
      if (!cancelled && useAuthStore.getState().isAuthenticated) navigate(destination, { replace: true });
    }).catch(() => {
      if (!cancelled) setRedirectError(true);
    });
    return () => { cancelled = true; };
  }, [isAuthenticated, role, returnUrl, navigate]);

  if (isAuthenticated) {
    return <p role="status" className="p-8 text-center text-fg-secondary">{redirectError ? 'Không thể chuyển trang. Vui lòng tải lại trang.' : 'Đang mở trang dành cho bạn…'}</p>;
  }

  return children;
}
