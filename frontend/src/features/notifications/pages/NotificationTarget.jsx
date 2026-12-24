import React, { useEffect, useMemo, useRef } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Link, useNavigate, useParams } from 'react-router-dom';
import notificationService from '@/features/notifications/api/notification.service';
import { applyNotificationRead } from '@/features/notifications/utils/applyNotificationRead';
import { presentNotification } from '@/features/notifications/utils/notificationPresentation';
import { formatDateTime } from '@/shared/utils/formatters';
import { useAuthStore } from '@/features/auth/store/authStore';
import Card from '@/shared/components/ui/Card';
import Button from '@/shared/components/ui/Button';
import Icon from '@/shared/components/ui/Icon';

export default function NotificationTarget() {
  const { id } = useParams();
  const { user, role } = useAuthStore();
  const userId = user?.id ?? user?.userId ?? null;
  const queryClient = useQueryClient();
  const navigate = useNavigate();

  const detailKey = useMemo(() => ['notification', userId, id], [userId, id]);
  const detailQuery = useQuery({
    queryKey: detailKey,
    queryFn: ({ signal }) => notificationService.getById(id, { signal }),
    enabled: Boolean(userId && id),
    retry: false,
  });

  const markReadMutation = useMutation({
    mutationFn: async ({ notificationId, targetId, ownerId }) => {
      const success = await notificationService.markAsRead(targetId);
      if (!success) throw new Error('Chưa thể cập nhật thông báo. Vui lòng thử lại.');
      const currentUserId = useAuthStore.getState().user?.id ?? useAuthStore.getState().user?.userId ?? null;
      if (ownerId && currentUserId === ownerId) {
        queryClient.setQueryData(['notification', ownerId, targetId], prev => (prev ? { ...prev, isRead: true } : prev));
        await applyNotificationRead(queryClient, ownerId, notificationId);
      }
      return true;
    },
    retry: false,
  });

  const attemptedReadRef = useRef(null);
  const navigatedRef = useRef(null);
  const scopeKey = `${userId ?? ''}:${id ?? ''}`;
  const item = detailQuery.data ?? null;

  useEffect(() => {
    attemptedReadRef.current = null;
    navigatedRef.current = null;
    markReadMutation.reset();
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [scopeKey]);

  useEffect(() => {
    if (!item || item.isRead || !userId || !id) return;
    if (attemptedReadRef.current === scopeKey) return;
    attemptedReadRef.current = scopeKey;
    markReadMutation.mutate({ notificationId: item.id ?? id, targetId: id, ownerId: userId });
  }, [item, id, userId, scopeKey, markReadMutation]);

  const content = useMemo(
    () => (item ? presentNotification(item, user?.role || role) : null),
    [item, user?.role, role],
  );
  const readConfirmed = Boolean(item && (item.isRead || markReadMutation.isSuccess));

  useEffect(() => {
    if (!item || !content || !readConfirmed) return;
    if (navigatedRef.current === scopeKey) return;
    // An old wallet-only link has no record identity: keep the exact notice visible
    // rather than silently opening an unrelated wallet tab.
    const genericWallet = /^\/(student|tutor)\/wallet(?:\?|$)/.test(content.destination || '')
      && !/[?&](recordId|bookingId)=[^&#]+/.test(content.destination);
    const genericAdminList = ['/admin/tutor-applications', '/admin/withdrawals', '/admin/student-wallets'].includes(content.destination?.split('?')[0])
      && !/[?&](recordId|applicationId|withdrawalId)=[^&#]+/.test(content.destination);
    if (content.destination && !genericWallet && !genericAdminList) {
      navigatedRef.current = scopeKey;
      navigate(content.destination, { replace: true });
    }
  }, [item, content, readConfirmed, scopeKey, navigate]);

  const error = detailQuery.error || markReadMutation.error;
  const loading = Boolean(userId && id) && (
    detailQuery.isPending
    || (Boolean(item) && !readConfirmed && !markReadMutation.isError)
  );

  const handleRetry = () => {
    if (detailQuery.isError || !item) {
      attemptedReadRef.current = null;
      markReadMutation.reset();
      void detailQuery.refetch();
      return;
    }
    if (!item.isRead && userId && id) {
      markReadMutation.mutate({ notificationId: item.id ?? id, targetId: id, ownerId: userId });
    }
  };

  if (loading) return <div role="status" aria-label="Đang mở thông báo" className="mx-auto max-w-3xl space-y-4"><div className="h-8 w-1/2 rounded bg-neutral-100 motion-safe:animate-pulse" /><div className="h-44 rounded-2xl bg-neutral-100 motion-safe:animate-pulse" /></div>;
  if (error || !item || !content) {
    const unavailable = [403, 404].includes(error?.status);
    return <Card padding="lg" variant="outlined" className="mx-auto max-w-lg rounded-2xl text-center">
      <Icon name={unavailable ? 'notifications_off' : 'notifications'} size="xl" className="mx-auto mb-4 text-fg-secondary" />
      <h1 className="text-headline-3 font-semibold text-fg">{unavailable ? 'Thông báo không còn khả dụng' : 'Tạm thời chưa mở được thông báo'}</h1>
      <p className="mt-3 text-body-reg leading-relaxed text-fg-secondary">{unavailable ? 'Thông báo có thể đã được xóa hoặc tài khoản hiện tại không có quyền xem. Bạn có thể quay lại danh sách để xem các cập nhật khác.' : 'Vui lòng thử lại sau ít phút hoặc quay lại danh sách thông báo.'}</p>
      <div className="mt-5 flex flex-wrap justify-center gap-3">
        {!unavailable && <Button variant="outline" onClick={handleRetry}>Thử lại</Button>}
        <Button as={Link} to="/app/notifications">Về thông báo</Button>
      </div>
    </Card>;
  }
  return <div className="mx-auto max-w-3xl space-y-5">
    <Button as={Link} to="/app/notifications" variant="ghost" icon={<Icon name="arrow_back" size="sm" />}>Về thông báo</Button>
    <Card padding="lg" variant="outlined" className="rounded-2xl">
      <h1 className="text-headline-2 font-semibold text-fg">{content.title}</h1>
      <p className="mt-4 whitespace-pre-wrap break-words text-body-reg leading-relaxed text-fg-secondary">{content.message}</p>
      <p className="mt-5 text-caption text-fg-secondary">{formatDateTime(item.createdAt)}</p>
    </Card>
  </div>;
}
